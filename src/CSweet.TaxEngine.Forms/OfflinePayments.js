// Read the same final entries used for the return PDFs, after all private
// calculations. Never put a remittance or a phone number into a return set.
const TaxPayments = (() => {
  const label=kind=>kind==="1040V"?"Form 1040-V":"FTB "+kind.slice(2);
  function field(rows,key) {
    const found=rows.filter(e=>e.key===key);
    if(found.length>1) throw Error("Duplicate return entry. Regenerate this kit.");
    return found[0]?.value;
  }
  function balances(data,docs) {
    const result=[];
    for(const rule of data.payments) {
      const rows=docs[rule.form];
      const line=(key,optional=false)=>{
        const value=field(rows,key);
        if(optional && value===undefined && !Object.hasOwn(data.lines[rule.form],key)) return 0;
        if(!/^\d+$/.test(value) || !Number.isSafeInteger(+value) || +value!==data.lines[rule.form][key])
          throw Error("Check "+rule.label+" line "+key+" against the latest calculation.");
        return +value;
      };
      const tax=line(rule.tax), paid=line(rule.paid), due=line(rule.due,true), over=line(rule.over,true);
      // A verified Form 540 charge changes the final payment or deposit,
      // never the original overpayment or the amount applied to next year.
      if(rule.late && (line(rule.late.line,true)>0 || field(rows,"113")!==undefined)) {
        const p=rule.late;
        const prior=line(p.before,true), credit=line(p.credit,true), remaining=line(p.remaining,true);
        const refund=line(p.refund,true), interest=line(p.line);
        if(p.method!=="resident-interest-v1" || field(rows,"113")!==undefined ||
           tax-paid!==prior-over || (prior && over) || over!==credit+remaining ||
           due-refund!==prior+interest-remaining || (due && refund))
          throw Error("Reconcile Form 540 lines 98, 99 and 111–115 before choosing a payment or refund.");
      } else {
        const charges=rule.charges?line(rule.charges,true):0;
        const credit=charges?line("18",true):0;
        if(tax-paid+charges!==due-over || (over && due && (!charges || credit!==over))) throw Error("Reconcile the balance on "+rule.label+".");
      }
      if(!due) continue;
      const entry={rule,tax,due,amount:due,kind:rule.voucher};
      if(rule.annual) {
        const annual=line(rule.annual.line), fee=line(rule.annual.fee);
        // Never assume which obligation a prior credit or an undifferentiated
        // payment settled. The taxpayer must verify how the FTB applied it.
        const inputs=data.llcPayments;
        const validInputs=Array.isArray(inputs) && inputs.length===4 &&
          inputs.every(n=>Number.isSafeInteger(n) && n>=0) && inputs.reduce((a,b)=>a+b,0)===paid;
        if(tax!==annual+fee || !annual || (inputs && !validInputs) ||
           (paid>0 && (!validInputs || inputs[0]!==annual || inputs[1]>fee || inputs[2] || inputs[3]))) {
          entry.blocked="Verify the annual tax, fee, extension and credit allocation with the FTB. Update the LLC payment worksheet before preparing a check. Do not put unpaid annual tax on FTB 3588.";
        } else if(!paid) {
          entry.kind=rule.annual.voucher;
          entry.amount=annual;
        }
      }
      if(rule.charges && data.checkLlcCharges)
        entry.blocked="Verify Form 568 line 20 for this filing date before preparing a payment.";
      result.push(entry);
    }
    return result;
  }

  // A payment route only covers a confirmed full amount. Partial, already
  // scheduled and agency-adjusted payments stay with the official service.
  function voucher(data,docs,kind,choice) {
    const entry=balances(data,docs).find(e=>e.kind===kind);
    if(!entry || entry.blocked || entry.amount!==choice.amount || choice.confirmed!==true)
      throw Error("Verify the current unpaid balance before preparing a voucher.");
    const {rule,amount}=entry, annual=kind===rule.annual?.voucher;
    if(choice.method!==(annual?"check":rule.mail) ||
       (rule.ePay && choice.paperAllowed!==true) || (rule.maximum && amount>rule.maximum))
      throw Error("Check the filing and payment method.");
    const source=docs[rule.form];
    if(!field(source,data.business?"ein":"ssn") ||
       (data.joint && !field(source,"spouseSsn"))) throw Error("Include identity in step 3 first.");
    if(data.business && !/^[2-9]\d{2}[2-9]\d{6}$/.test(choice.phone))
      throw Error("Enter this LLC’s 10-digit US contact number.");
    const entries=[];
    for(const [key,[name]] of Object.entries(data.maps[kind])) {
      let value=key==="amount"?String(amount):key==="phone"?choice.phone:field(source,key);
      if(!value) {
        if(["unit","middle","spouseMiddle","dba"].includes(key) || (!data.joint && key.startsWith("spouse"))) continue;
        throw Error("Complete the return identity before creating a voucher.");
      }
      if(kind==="CA3582" && (key==="last" || key==="spouseLast")) {
        const suffix=field(source,key==="last"?"suffix":"spouseSuffix");
        if(suffix) value+=" "+suffix;
      }
      if(key==="ein") value=value.replaceAll("-","");
      if(kind==="1040V" && /ssn/i.test(key)) value=value.slice(0,3)+"-"+value.slice(3,5)+"-"+value.slice(5);
      if(kind.startsWith("CA")) value=value.toUpperCase();
      entries.push({key,name,value});
    }
    return new Blob([TaxPdf.fill({maps:data.maps,originals:data.vouchers},kind,entries)],{type:"application/pdf"});
  }

  function mount(box,data,docs,put,money,download) {
    const balancesDue=balances(data,docs);
    if(!balancesDue.length) return;
    const year=data.assembly.year;
    put(box,"h3","Review payments separately");
    put(box,"p",(data.business && data.lines.CA568["20"]?
      "Line 21 includes the "+money(data.lines.CA568["20"])+" you entered for penalties and interest.":
      data.lines.CA540?.["112"]?
      "California includes the "+money(data.lines.CA540["112"])+" in charges entered on Form 540 line 112. Federal figures exclude late charges.":
      "These figures exclude penalties and interest.")+" Verify late charges, prior payments and scheduled withdrawals with the agency. If your balance changed, use the agency’s current instructions. This page never files, pays or checks payment status.");
    if(data.business) put(box,"p","Verify California’s business e-file requirement and any waiver separately. Keep payments for each LLC separate from your household and other businesses.");
    for(const entry of balancesDue) {
      const {rule,kind,amount,due,blocked}=entry, annual=kind===rule.annual?.voucher;
      const card=put(box,"details","");
      card.dataset.form=rule.form;
      put(card,"summary",rule.label+" · Line "+rule.due+" · "+money(due)+" due");
      const reference=(title,url)=>{
        const a=put(put(card,"p",""),"a",title+" ↗");
        a.target="_blank";a.rel="noreferrer noopener";a.href=url;
      };
      reference("Check official instructions",rule.instructions);
      if(blocked) {put(card,"p",blocked);continue;}
      if(annual) {
        put(card,"p","Annual LLC tax · "+money(amount)+" on line "+rule.annual.line+". Pay it separately. "+
          (due>amount?"The remaining "+money(due-amount)+" is separate. Check the remaining fee, penalties and interest. Reconcile the annual payment before preparing another voucher.":""));
        if(rule.annual.notice) put(card,"p",rule.annual.notice).className="brief";
        reference("Annual tax instructions",rule.annual.instructions);
      }
      if(rule.ePay) {
        const e=rule.ePay;
        put(card,"p","Check mandatory e-pay across all years. An estimate or extension payment over "+money(e.payment)+
          " or original return liability over "+money(e.liability)+" triggers electronic payment for subsequent payments. Check the first-trigger exception and any approved waiver. "+
          (entry.tax>e.liability?"This return exceeds the liability threshold.":""));
        reference("Check mandatory e-pay",e.instructions);
      }
      const method=put(put(card,"label","Payment method"),"select","");
      method.autocomplete="off";
      const option=(id,text)=>{put(method,"option",text).value=id;};
      option("","Choose…");
      option("online","Pay by bank account on the agency site");
      option("paid","Already paid or scheduled");
      if(annual || rule.mail==="check") option("check","Check or money order");
      else {
        option("efile","Check after accepted e-file");
        option("paper","Check with paper return");
      }
      const panel=put(card,"div","");
      panel.setAttribute("aria-live","polite");
      method.onchange=()=>{
        panel.replaceChildren();
        const selected=method.value;
        if(!selected) return;
        if(selected==="paid") {
          put(panel,"p","Do not pay twice. Check the tax year, amount and status with the agency. Keep the confirmation separately from proof of filing.");
          return;
        }
        if(selected==="online") {
          put(panel,"p","Select "+year+" and "+(annual?"the LLC annual tax":rule.label+" return balance")+
            ". Check the taxpayer, amount and date there. Do not mail a voucher. Save your receipt."+
            (annual?" Reconcile the payment in the LLC worksheet before filing.":""));
          const link=put(panel,"a",rule.form==="1040"?"IRS Direct Pay ↗":"FTB Web Pay ↗");
          link.href=rule.online;link.target="_blank";link.rel="noreferrer noopener";
          return;
        }
        if(rule.form!=="1040") put(panel,"p","Use black or blue ink and US dollars drawn on a US financial institution. Keep payments for different years separate.");
        if(selected==="paper") {
          put(panel,"p",rule.paper);
          return;
        }
        if(selected==="efile") put(panel,"p","Confirm the state accepted the e-file outside this kit. Do not mail a copy of an e-filed return.");
        if(rule.maximum && amount>rule.maximum) {put(panel,"p","Follow agency instructions for large payments.");return;}
        put(panel,"p",annual?rule.annual.memo:rule.memo);
        if(!field(docs[rule.form],data.business?"ein":"ssn")) {
          put(panel,"p","To prepare "+label(kind)+", include identity in step 3 and review again.");
          return;
        }
        let phone;
        if(data.business) {
          phone=put(put(panel,"label","LLC contact number · 10 digits"),"input","");
          phone.type="tel";phone.inputMode="numeric";phone.maxLength=10;phone.autocomplete="off";
        }
        const check=text=>{
          const input=put(put(panel,"label",text),"input","");
          input.type="checkbox";input.autocomplete="off";return input;
        };
        const allowed=rule.ePay && check("I checked all years and confirmed I may pay by mail.");
        const approved=check("I confirmed "+money(amount)+" is still unpaid, unscheduled and matches this payment. "+
          (selected==="efile"?"The accepted e-file matches these details. ":"")+
          "I can protect the unencrypted voucher.");
        if(phone) phone.oninput=()=>{approved.checked=false;};
        const button=put(panel,"button","Save "+label(kind)+" · "+money(amount));
        const message=put(panel,"p","");message.setAttribute("role","alert");
        button.onclick=()=>{
          message.textContent="";
          try {
            const blob=voucher(data,docs,kind,{amount,method:method.value,phone:phone?.value,
              confirmed:approved.checked,paperAllowed:allowed?.checked});
            download(year+"-"+kind+"-review.pdf",()=>blob);
            approved.checked=false;
          } catch(error) {message.textContent=error.message;}
        };
      };
    }
  }
  return {balances,voucher,mount};
})();
