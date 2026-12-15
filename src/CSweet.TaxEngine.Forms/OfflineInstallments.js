// Review the ordinary calendar-year payment tests without writing penalty
// amounts into the return. Keep prior-year information in this page only.
const Installments=(()=>{
  function dollars(value,signed=false) {
    if(!Number.isSafeInteger(value) || Math.abs(value)>999999999 || (!signed && value<0))
      throw Error("Check the whole-dollar tax and prior-year income amounts.");
    return value;
  }
  function cents(amount) {
    const n=Math.round(amount*100);
    if(typeof amount!=="number" || !Number.isSafeInteger(n) || n/100!==amount || n<0 || n>99999999999)
      throw Error("Check estimated payments to the cent.");
    return n;
  }
  function totals(data,region) {
    const config=data.assembly.installments;
    const us=region==="federal";
    if(data.business || !config || config.method!=="regular-calendar-v1" ||
       config.priorYear+1!==data.assembly.year || (!us && region!=="california"))
      throw Error("Check the installment review edition.");
    const f=data.lines[us?"1040":"CA540"], p=data.prepayments;
    const get=key=>dollars(f[key]??0);
    // Only refundable credits enter Form 2210 line 3. An extension payment
    // on Schedule 3 is neither withholding nor a refundable credit.
    const tax=us?Math.max(0,dollars(f["24"])-get("27a")-get("28")):dollars(f["64"]);
    // Form 2210 treats Schedule 3 line 11 as withholding, unlike line 10.
    const excess=us?dollars(data.lines.S3?.["11"]??0):0;
    const withheld=us?get("25d")+excess:get("71")+get("73");
    const paid=cents(us?p.Federal:p.Estimates), credit=us?0:cents(p.Applied);
    const extension=cents(us?p.FederalExtension:p.Extension);
    if(us ? get("24")!==get("22")+get("23") || get("26")!==Math.round(paid/100) ||
       get("31")!==Math.round(extension/100)+excess || get("32")!==get("27a")+get("28")+get("31") :
       get("64")!==get("48")+get("61")+get("62") || get("63") ||
       get("72")!==Math.round((paid+credit+extension)/100))
      throw Error("Reconcile estimated payments, credits and tax before checking installments.");
    return {tax,withheld,paid,credit,extension,agi:dollars(f[us?"11a":"17"],true)};
  }

  function evaluate(data,region,prior,periods) {
    const config=data.assembly.installments, rule=config[region], ca=region==="california";
    const input=totals(data,region), {tax,withheld,paid,credit,agi}=input;
    // Use cents for both annual tests and exact percent products for
    // cumulative comparisons. Rounding quarters independently can lose cents.
    const current=tax*rule.currentPercent;
    let required=current, priorTarget, exempt=false;
    if(prior) {
      const liability=dollars(prior.tax);
      const rate=dollars(prior.agi,true)>rule.highAgi?rule.highPercent:100;
      exempt=ca?liability-dollars(prior.withheld)<rule.minimum:liability===0;
      if(!ca || agi<rule.currentOnlyAgi) {
        priorTarget=liability*rate;
        required=Math.min(current,priorTarget);
      }
    }
    const result={...input,current,priorTarget,required,rows:[]};
    if(tax-withheld<rule.minimum) return {...result,reason:"threshold"};
    if(exempt) return {...result,reason:"prior"};
    if(withheld*100>=required) return {...result,reason:"withholding"};
    if(paid && !periods) return {...result,reason:"timing"};
    const rows=periods??Array(config.due.length+1).fill(0);
    if(!Array.isArray(rows) || rows.length!==config.due.length+1 ||
       rows.reduce((sum,v)=>sum+cents(v),0)!==paid)
      throw Error("Allocate exactly the displayed estimated payments, including any late amount.");
    let share=0, paidToDate=credit;
    for(const [i,due] of config.due.entries()) {
      share+=rule.shares[i];
      paidToDate+=cents(rows[i]);
      const need=required*share, covered=withheld*100*share+paidToDate*100;
      result.rows.push({due,paid:paidToDate,required:Math.ceil(need/100),
        gap:Math.max(0,Math.ceil((need-covered)/100))});
    }
    result.late=cents(rows.at(-1));
    result.reason=result.rows.some(row=>row.gap)?"possible":"timely";
    return result;
  }
  function mount(box,base,put,money,print,changed) {
    const policy=base.assembly.installments, priorYear=policy.priorYear;
    put(box,"h3","Estimated tax · Check for underpayment");
    put(box,"p","A later payment or refund can hide a missed installment. Check this separately from late filing, late payment and interest. This worksheet never adds a charge.");
    const route=put(put(box,"label","Review method"),"select","");
    route.id="installmentMode";route.autocomplete="off";
    put(route,"option","Review separately · Show the current-year tests").value="manual";
    put(route,"option","Check regular installments with prior returns").value="regular";
    const scope=put(box,"div","");
    put(scope,"p","Use full-year US and California resident returns for both years, the same single or joint status and the same spouses. Verify ordinary calendar deadlines and standard withholding allocation. Check for postponements, including disaster relief.");
    put(scope,"p","Review separately for a waiver, annualized income, actual withholding dates, uneven California withholding you can substantiate, a status change, farming or fishing, early filing in place of the last installment, special taxes or missing returns. Check Form 2210 Part II and FTB 5805 Part I first.");
    const label=put(box,"label","These conditions apply. I checked both forms and no special filing or attachment is required.");
    const confirmed=put(label,"input","");
    confirmed.id="installmentScope";confirmed.type="checkbox";confirmed.autocomplete="off";label.prepend(confirmed);
    let current;
    const entries=[];
    function field(parent,id,title) {
      const control=put(put(parent,"label",title),"input","");
      control.type="text";control.id=id;control.autocomplete="off";
      control.maxLength=13;control.inputMode=id.endsWith("Agi")?"text":"decimal";
      entries.push(control);
      return control;
    }
    function number(input,decimal=false) {
      const raw=input.value.trim();
      if(decimal && !raw) return 0;
      if(!(decimal?/^\d{1,9}(?:\.\d{1,2})?$/:/^-?\d{1,9}$/).test(raw))
        throw Error(decimal?"Enter payment amounts with at most two decimal places.":"Enter each prior-year figure in whole dollars, including zero.");
      return Number(raw);
    }
    function panel(region,prefix,title,form,agency) {
      const us=region==="federal", rule=policy[region];
      const group=put(box,"fieldset","");
      put(group,"legend",title+" · "+form);
      const summary=put(group,"p",""), fields=put(group,"div","");
      fields.className="prior";
      put(fields,"p",us?"Use the prior tax calculated under the Form 2210 line 8 instructions, after applicable refundable credits and before the higher-income adjustment. Do not use the balance owed.":
        "Use prior tax under FTB 5805 Part II line 5 before any higher-income adjustment. Enter withholding separately.");
      const agi=field(fields,prefix+"Agi",priorYear+" adjusted gross income");
      const tax=field(fields,prefix+"Tax",priorYear+" tax after credits");
      const withheld=us?null:field(fields,prefix+"Withheld",priorYear+" withholding · Form 540 lines 71 and 73");
      const timing=put(fields,"div","");
      timing.className="periods";
      const instructions=put(timing,"p","");
      const periods=[...policy.due,null].map((date,i)=>field(timing,prefix+"Period"+i,
        date?"Period "+(i+1)+" · through "+date:"After "+policy.due.at(-1)));
      const report=put(group,"div","");
      report.setAttribute("role","status");
      function draw(data,regular) {
        fields.hidden=!regular;timing.hidden=true;report.replaceChildren();
        summary.textContent="";
        if(!data) {fields.hidden=true;summary.textContent="Finish the minimum tax and credit reviews first.";return;}
        const test=evaluate(data,region);
        summary.textContent="Tax after applicable credits "+money(test.tax)+" · Withheld "+money(test.withheld)+
          " · "+rule.currentPercent+"% current-year target "+money(test.current/100)+
          (test.extension?" · Extension payment excluded "+money(test.extension/100):"");
        const messages={
          threshold:"Tax less withholding is below "+money(rule.minimum)+".",
          prior:"The prior-year exception applies.",
          withholding:"Withholding covers the annual target.",
          timely:"The cumulative payments cover each regular installment.",
          possible:"Possible underpayment. Check earlier shortfalls even if later payments caught up.",
          timing:"Review each installment date before reaching a conclusion."
        };
        if(!regular || ["threshold","withholding"].includes(test.reason)) {
          fields.hidden=true;
          for(const field of fields.querySelectorAll("input")) field.value="";
          put(report,"p",["threshold","withholding"].includes(test.reason)?
            messages[test.reason]+" Verify special filing conditions separately.":
            "Check the prior-year exceptions and installment dates. A penalty may apply.");
          return;
        }
        const previous={tax:number(tax),agi:number(agi),withheld:withheld?number(withheld):0};
        let result=evaluate(data,region,previous);
        if(result.reason==="timing") {
          timing.hidden=false;
          instructions.textContent="Enter new amounts by period totaling "+money(test.paid/100)+
            ". Leave zero periods blank. Use effective payment dates. "+
            (us?"Include applied prior overpayments in the period credited.":"The prior overpayment of "+money(test.credit/100)+" is already in the first period.")+
            " Exclude withholding and extension payments.";
          result=evaluate(data,region,previous,periods.map(input=>number(input,true)));
        } else for(const input of periods) input.value="";
        put(report,"p",priorYear+" · AGI "+money(previous.agi)+" · Tax "+money(previous.tax)+
          (us?"":" · Withheld "+money(previous.withheld)));
        if(!["prior","threshold"].includes(result.reason))
          put(report,"p",(result.priorTarget===undefined?"Use current-year tax.":"Prior-year target "+money(result.priorTarget/100)+".")+
            " Required annual payment "+money(result.required/100)+".");
        put(report,"strong",messages[result.reason]);
        if(result.rows.length) {
          const table=put(report,"table",""), header=put(table,"tr","");
          for(const name of ["Due","Required to date","Estimates to date","Gap after withholding"]) put(header,"th",name);
          for(const row of result.rows) {
            const line=put(table,"tr","");
            for(const value of [row.due,...[row.required,row.paid,row.gap].map(v=>money(v/100))]) put(line,"td",value);
          }
          put(report,"p","Withholding follows the "+rule.shares.join(" / ")+" percent schedule. Gaps are cumulative. Do not add them. They are not penalties.");
          if(result.late) put(report,"p",money(result.late/100)+" paid after the last installment deadline.");
        }
        if(!confirmed.checked) return;
        put(report,"p","For this ordinary case leave "+title+" line "+rule.penaltyLine+" blank. "+
          (result.reason==="possible"?agency+" can calculate and bill any penalty. Consider annualizing uneven income before filing.":"No regular underpayment indicated.")+
          " Resolve any special form requirements separately.");
        return result;
      }
      return {draw,report,record(page){
        const section=put(page,"article","");
        put(section,"h2",title+" · "+form);
        put(section,"p",summary.textContent);
        for(const line of report.children) section.append(line.cloneNode(true));
      }};
    }
    const panels=[panel("federal","us","Form 1040","Form 2210","The IRS"),
      panel("california","ca","Form 540","FTB 5805","The FTB")];
    // Keep these private workpapers out of all return bundles and the California federal copy.
    box.append(label);
    const record=put(box,"button","Print private installment review");
    record.id="printInstallments";
    record.onclick=()=>{
      display(current);
      if(record.hidden) return;
      print(page=>{
        put(page,"h1",base.assembly.year+" · Estimated tax review");
        put(page,"p","Private record only. Do not attach it to a return. Regular calendar installments, same filing status, standard withholding, no special filing requirements.");
        for(const item of panels) item.record(page);
      });
    };
    function display(data,strict=false) {
      current=data;
      const regular=route.value==="regular";
      scope.hidden=label.hidden=!regular;
      let error;
      for(const item of panels) {
        try {item.draw(data,regular);}
        catch(e) {item.report.textContent=e.message;error??=e;}
      }
      record.hidden=!regular || !data || !confirmed.checked || !!error;
      if(strict) {
        if(error) throw error;
        if(regular && !confirmed.checked) throw Error("Confirm the regular installment conditions or review separately.");
      }
    }
    box.addEventListener("input",event=>{
      if(event.target===route) for(const input of entries) input.value="";
      if(event.target!==confirmed) confirmed.checked=false;
      changed();display(current);
    });
    return {refresh(data){confirmed.checked=false;if(route.value==="regular") changed();display(data);},
      read(data){display(data,true);},
      reset(){route.value="manual";confirmed.checked=false;for(const entry of entries) entry.value="";display(current);}};
  }
  return {evaluate,mount};
})();
