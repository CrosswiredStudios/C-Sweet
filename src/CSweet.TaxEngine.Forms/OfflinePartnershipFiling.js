// Calendar days, independent of UTC and the time of day. An extension is
// an explicit statement about this partnership, never inferred from a date.
const PartnershipTiming=(()=>{
  function today() {
    const d=new Date();
    return [d.getFullYear(),d.getMonth()+1,d.getDate()].map(n=>String(n).padStart(2,"0")).join("-");
  }
  function assess(data,timing) {
    const {year,partnershipFiling:{calendar:c}}=data.assembly;
    const day=timing?.date;
    if(c?.method!=="domestic-original-v1" || typeof timing?.extended!=="boolean" ||
       typeof day!=="string" || !/^\d{4}-\d\d-\d\d$/.test(day) || day<=year+"-12-31" ||
       !Number.isFinite(Date.parse(day)) || new Date(day).toISOString().slice(0,10)!==day)
      throw Error("Check the intended filing date for the original calendar-year partnership return.");
    const due=timing.extended?c.federalExtended:c.regular;
    return {due,late:day>due,afterCalifornia:day>c.californiaExtended};
  }
  function verify(data,answers,notice) {
    if(!answers) return;
    if(!answers.timing && answers["33"]!=="yes") return;
    const {late,due}=assess(data,answers.timing);
    if(!late) return;
    if(answers["33"]==="yes")
      throw Error("Schedule B-2 needs a timely return. The filing date is after "+due+". Review question 33 and designate a representative if applicable. Handle special deadline relief separately.");
    if(answers["4"]==="yes" && (answers.timing.delivered!==true ||
       notice?.partners?.some(row=>row?.delivery==="attach")))
      throw Error("Check question 4. Confirm timely delivery to every partner by "+due+". If issuing an initial K-1 late, answer No and review the K-2 and K-3 rules.");
  }
  function mount(section,data,put,changed) {
    const c=data.assembly.partnershipFiling.calendar;
    const panel=put(section,"fieldset","");
    put(panel,"legend","Original calendar-year returns");
    put(panel,"p","Regular deadline "+c.regular+". Federal with a valid extension "+c.federalExtended+
      ". California with an eligible extension "+c.californiaExtended+". Filing extensions do not extend payment deadlines. Check special relief separately.");
    const date=put(put(panel,"label","Planned filing date"),"input","");
    date.type="date";date.id="llcFilingDate";date.autocomplete="off";
    function check(id,text) {
      const control=put(put(panel,"label",text),"input","");
      control.type="checkbox";control.id=id;control.autocomplete="off";
      return control;
    }
    const extended=check("llcExtended","I verified a timely, valid Form 7004 extension for this LLC.");
    const guidance=put(panel,"p","");
    guidance.id="llcDeadlines";guidance.setAttribute("aria-live","polite");
    const delivered=check("llcDelivered","For question 4, I verified every partner already received their K-1 by the federal deadline.");
    for(const [label,link] of [["IRS election rules",c.federal],["IRS calendar",c.extension],["FTB deadlines",c.california]]) {
      const a=put(panel,"a",label+" ↗ ");
      a.href=link;a.target="_blank";a.rel="noopener noreferrer";
    }
    function read() {
      const value={date:date.value,extended:extended.checked,delivered:delivered.checked};
      const result=assess(data,value);
      if(value.date<today()) throw Error("Update the planned filing date. Do not use a past date to prepare a new filing.");
      return {...value,...result};
    }
    function refresh() {
      delivered.checked=false;delivered.parentElement.hidden=true;
      try {
        const {late,due,afterCalifornia}=read();
        delivered.parentElement.hidden=!late || !checkedBooks(data);
        guidance.textContent=(late?
          "After "+due+". Do not elect out on Schedule B-2. Review question 33 and the representative. If first furnishing K-1s late, answer No to question 4 and check the domestic K-2/K-3 exception separately. Check for IRS penalties.":
          "Verify federal submission and K-1 delivery by "+due+".")+
          (afterCalifornia?" Past the California extended date. Verify penalties and interest on Form 568 line 20 below.":date.value>c.regular?" Check California extension eligibility and unpaid amounts.":"");
      } catch(e) {guidance.textContent=e.message;}
    }
    date.oninput=extended.onchange=()=>{refresh();changed();};
    function reset() {date.min=date.value=today();extended.checked=false;refresh();}
    reset();
    return {read,reset};
  }
  return {assess,verify,mount};
})();

// Plan delivery against the current company copies. This module never accepts
// personal identifiers, persists acknowledgments or initiates a filing.
// 26 CFR 301.6011-3(d)(5). Count federal returns required during the
// calendar year, independently of the K-1 roster and current-year 1099 answers.
const PartnershipPaper=(()=>{
  function assess(policy,members,counts) {
    const {count,requiredReturns,maxPaperPartners}=policy;
    if(count?.method!=="federal-required-calendar-v1" ||
       count.categories?.join(",")!=="income,information,employment,excise,other" ||
       !Number.isSafeInteger(requiredReturns) || requiredReturns<1 ||
       !Number.isSafeInteger(maxPaperPartners) || maxPaperPartners<1 ||
       !Number.isSafeInteger(members) || members<2)
      throw Error("Check the federal partnership filing rules for this edition.");
    if(!counts || Object.keys(counts).length!==count.categories.length ||
       !count.categories.every(k=>Object.hasOwn(counts,k) && Number.isSafeInteger(counts[k]) &&
         counts[k]>=0 && counts[k]<=999999))
      throw Error("Enter all required return counts as whole numbers, including zeros.");
    const total=count.categories.reduce((sum,k)=>sum+counts[k],0);
    return {total,required:total>=requiredReturns || members>maxPaperPartners};
  }

  function check(data) {
    const {assembly,members,paperBasis}=data;
    if(!paperBasis || paperBasis.verified!==true || paperBasis.year!==assembly.year ||
       paperBasis.members!==members.length || paperBasis.members>assembly.partnershipFiling.maxPaperPartners)
      throw Error("Verify the California principal office, full-year roster and federal paper filing basis in step 2.");
    if(paperBasis.kind==="waiver" && paperBasis.counts===undefined)
      return {plan:"waiver",note:"Paper selected under a confirmed IRS waiver. Keep the waiver with the LLC’s records."};
    if(paperBasis.kind!=="below") throw Error("Verify the Form 1065 paper filing basis.");
    const result=assess(assembly.partnershipFiling,members.length,paperBasis.counts);
    if(result.required) throw Error("The federal count requires e-filing. Choose electronic filing, verify a granted IRS waiver or leave item C for separate review.");
    return {plan:"below",note:"Federal paper review · "+result.total+" required returns during "+assembly.year+
      " · "+members.length+" direct partners · below both federal thresholds. Confirm actual mailing eligibility."};
  }

  function printNotice(policy) {
    return "Before mailing, use "+policy.k1Print+" for computer entries on each federal K-1. "+
      "The ordinary review and editable copies use standard Helvetica and may shrink text. Use the separate K-1 paper options in Finish this LLC’s returns. Check all final copies before mailing.";
  }
  function mount(panel,data,choice,put) {
    const {year,partnershipFiling:policy}=data.assembly;
    const box=put(panel,"fieldset","");
    box.id="federalPaperBasis";
    put(box,"legend","Check whether this LLC can mail Form 1065");
    put(box,"p","Count this LLC’s federal returns required during "+year+", even if filed late. Exclude California returns, other businesses, personal returns and attached schedules such as K-1s.");
    const link=put(box,"a","Federal count rules and examples ↗");
    link.href=policy.count.regulation;link.target="_blank";link.rel="noreferrer noopener";
    put(box,"p",printNotice(policy));
    const printLink=put(box,"a","IRS Schedule K-1 print instructions ↗");
    printLink.href=data.assembly.filingCenter.instructions;printLink.target="_blank";printLink.rel="noreferrer noopener";
    function checkbox(id,label) {
      const input=put(put(box,"label",label),"input","");
      input.type="checkbox";input.id=id;input.autocomplete="off";
      return input;
    }
    const waiver=checkbox("irsWaiver","I verified an IRS waiver granted for this LLC and period. A pending application or a California waiver does not count.");
    const fields=put(box,"div","");
    put(fields,"p","For a continuing LLC, include the "+(year-1)+" Form 1065 if due in "+year+
      ". Exclude this "+year+" Form 1065 due in "+(year+1)+". Count each required return once. Enter 0 where none were due.");
    const labels={income:"Income tax returns, including any prior-year Form 1065 due",
      information:"Information returns, including each W-2 and 1099",employment:"Employment tax returns",
      excise:"Excise tax returns",other:"Other required federal returns"};
    const inputs=policy.count.categories.map(key=>{
      const field=put(put(fields,"label",labels[key]),"input","");
      field.type="text";field.inputMode="numeric";field.autocomplete="off";field.maxLength=6;
      field.id="required-"+key;
      return [key,field];
    });
    const summary=put(box,"p","");
    summary.setAttribute("role","status");
    const confirm=checkbox("paperVerified","I verified the California principal office, all "+data.members.length+
      " direct partners over the year, and eligibility for this paper route.");
    function read() {
      const review={year,members:data.members.length,kind:waiver.checked?"waiver":"below",verified:confirm.checked};
      if(!waiver.checked) review.counts=Object.fromEntries(inputs.map(([k,input])=>
        [k,/^[0-9]{1,6}$/.test(input.value.trim())?Number(input.value.trim()):NaN]));
      return review;
    }
    function update() {
      confirm.checked=false;
      confirm.disabled=true;
      box.hidden=choice.value!=="paper";
      fields.hidden=waiver.checked;
      summary.textContent="";
      if(box.hidden) return;
      try {
        const review=read();
        if(waiver.checked) summary.textContent="Follow the IRS waiver terms. California requires its own decision.";
        else {
          const {total,required}=assess(policy,data.members.length,review.counts);
          summary.textContent=total+" required returns during "+year+" · "+data.members.length+
            " direct partners. "+(required?"E-filing required under the regular rule. Change the filing method or check for an applicable IRS waiver.":
            "Below both thresholds. Verify eligibility before choosing mail.");
          if(required) return;
        }
        confirm.disabled=data.members.length>policy.maxPaperPartners;
      } catch(error) {summary.textContent=error.message;}
    }
    function reset() {
      for(const [,field] of inputs) field.value="";
      waiver.checked=false;
      update();
    }
    for(const [,field] of inputs) field.oninput=update;
    waiver.onchange=update;
    choice.onchange=reset;
    reset();
    return {reset,read:()=>{
      if(choice.value!=="paper") return undefined;
      const paperBasis=read();
      check({...data,paperBasis});
      return paperBasis;
    }};
  }
  return {assess,check,printNotice,mount};
})();

const PartnershipFiling=(()=>{
  function openItems(data,docs,identified) {
    const {assembly,partnershipReview}=data;
    const policy=assembly.partnershipFiling;
    if(!data.business || policy?.method!=="original-ca-partnership-usps-v1" ||
       assembly.year!==partnershipReview?.year || !docs["1065"] || !docs.CA568 ||
       data.members.length!==data.lines["1065"].members || data.members.length!==data.lines.CA568.members)
      throw Error("Check the LLC, member roster and filing edition.");
    const us=[], ca=[];
    if(data.checkLlcCharges) ca.push("Verify Form 568 line 20 penalties and interest. Enter a confirmed amount, including zero if appropriate, before relying on line 21.");
    const has=(form,key)=>docs[form].some(row=>row.key===key);
    const answered=(form,key)=>has(form,key+"Yes")!==has(form,key+"No");
    for(const i of data.members.keys()) {
      checkCenter(data,docs[memberCopy("K1",i)]);
      if(!docs[memberCopy("CAK1",i)]) throw Error("Recheck each member’s California K-1.");
    }
    if(!identified) {
      us.push("Enter the LLC and member details in step 3.");
      ca.push("Enter the private details and verify the SOS file number in step 3.");
    }
    if(!checkedBooks(data)) {
      us.push("Reconcile the books, member percentages, capital, liabilities and any Schedule B-1 ownership disclosure.");
      ca.push("Complete the book schedules and member capital, liabilities and classifications.");
    }
    if(!answered("1065","scheduleB4")) us.push("Finish Schedule B questions 1–32 on pages 2–4.");
    if(!answered("1065","scheduleB33"))
      us.push("Resolve Schedule B question 33 and the representative or election.");
    if(has("1065","file1099no")) us.push("Review outstanding Forms 1099 and Schedule B question 16b.");
    if(!PartnerNotice.marked(docs)) us.push("Resolve Schedules K-2 and K-3 and any required partner notices.");
    if(!filingCenter(data)) us.push("Choose the Form 1065 route in step 2 or complete item C on every K-1 separately.");
    if(partnershipReview.form568.some(({id,action})=>!["reviewOnly","tradeName"].includes(action) &&
        !answered("CA568","ca"+id))) ca.push("Complete Form 568 questions I–KK on sides 1–3.");
    if(data.zero704!==true) {
      us.push("Check section 704(c) beginning and ending amounts on every K-1 item N.");
      ca.push("Check section 704(c) beginning and ending amounts on every Schedule K-1 (568) item J.");
    }
    if(!has("CA568","phone")) ca.push("Enter the authorized member or manager’s telephone on side 3.");
    if(!data.obligations) {
      us.push("Review payment obligations for each member in item K3 and box 20 code X.");
      ca.push("Review the member payment obligation checkbox in item D on each California K-1.");
    }
    if(!BusinessActivity.nonfarm(data))
      us.push("Check Schedule K lines 14a and 14c and each member’s box 14 against the nonfarm worksheet. Complete any required entries separately.");
    if(!data.activityShares) us.push("Complete Schedule K line 20c and box 20 code AJ for each member.");
    if(!data.memberReceipts) ca.push("Complete line 20c and any receipts supplement for every California member.");
    return {"1065":us,CA568:ca};
  }

  function route(data,docs,form,plan,payment) {
    const {partnershipFiling:policy}=data.assembly;
    if(!data.business || policy?.method!=="original-ca-partnership-usps-v1" ||
       !["1065","CA568"].includes(form)) throw Error("Check the LLC filing plan.");
    const steps=["I verified this is an unfiled original, checked the actual deadline and any relief, and completed all outstanding entries on the final forms."];
    if(plan==="sent") return {stop:"Check the agency acknowledgment or proof of delivery before acting. Do not file again."};
    if(plan==="electronic") return {stop:"Use an authorized electronic filing channel. Complete its signature process and retain the agency acknowledgment. Do not mail a second return."};
    if(form==="1065") {
      if(data.centerChoice!=="paper") return {stop:"For a paper return, first verify the correct destination and update item C in step 2."};
      if(data.members.length>policy.maxPaperPartners)
        return {stop:"This roster exceeds the paper limit. Review the IRS electronic filing requirement separately."};
      if(!["below","waiver"].includes(plan)) return {stop:"Check the IRS requirement before mailing. A pending waiver request does not establish permission."};
      const basis=PartnershipPaper.check(data);
      if(plan!==basis.plan) return {stop:"The filing method changed. Review the paper basis again in step 2."};
      steps.push(plan==="below"?"I confirmed the required return count, the California principal office and eligibility to file by mail.":
        "I verified the IRS waiver for this partnership and period and confirmed the California principal office and mailing instructions.");
      steps.push("I compared each final federal K-1 with its member copy and verified that any computer entries use "+policy.k1Print+".");
      steps.push("I checked all "+data.members.length+" K-1s and the supporting statements against the originals."+
        (docs.B1?" I included Schedule B-1.":"")+
        (docs.B2?" I verified the timely election, attached Schedule B-2 and scheduled partner notices.":""));
      steps.push("A partner or LLC member signed and dated Form 1065 on page "+data.assembly.prepared.federal.signaturePage+".");
      return {address:policy.federal,route:"Original by mail",steps};
    }
    if(plan!=="waiver") return {stop:"Use an authorized electronic filing channel unless an applicable California waiver is confirmed."};
    if(data.checkLlcCharges) return {stop:"Verify Form 568 line 20 before choosing a payment address."};
    const balance=TaxPayments.balances(data,docs).find(item=>item.rule.form==="CA568");
    if(balance) {
      if(balance.blocked) return {stop:balance.blocked};
      if(balance.kind===balance.rule.annual.voucher)
        return {stop:"Reconcile the separate annual tax payment and regenerate Form 568 before checking a mailing address. Do not enclose an annual tax voucher."};
      if(payment==="efile") return {stop:"The payment choice is for an e-filed return. Do not mail another return."};
      if(!["paper","paid","online"].includes(payment))
        return {stop:"Select the Form 568 payment method above first."};
    }
    const enclosed=!!balance && payment==="paper";
    steps.push("I confirmed an FTB waiver for this LLC and period. I checked all seven sides, "+data.members.length+" California K-1s and required attachments.");
    steps.push("An authorized member or manager signed and dated Form 568 on side "+data.assembly.prepared.california.signaturePage+" and supplied the telephone number.");
    steps.push(enclosed?balance.rule.paper:"I verified any payments and credits. No check or payment voucher is enclosed.");
    return {address:enclosed?policy.withPayment:policy.withoutPayment,route:enclosed?"Payment enclosed":"No payment enclosed",steps};
  }

  function paperOptions(parent,data,docs,attachments,plan,put,download) {
    const box=put(parent,"fieldset","");
    box.id="paperK1";
    const {year,partnershipFiling:policy}=data.assembly;
    put(box,"legend","Federal K-1s for paper filing");
    put(box,"p","Use one final K-1 per partner in place of the review pages. Keep all supporting statements. Do not send the combined file to any member.");
    put(box,"p","If completing by hand is appropriate, print "+data.members.length+" copies of the blank IRS form. Copy each numbered K-1 separately, including checkboxes and statement references. Compare every entry.");
    const save=(suffix,get)=>download(year+"-K1-"+suffix+".pdf",()=>new Blob([get()],{type:"application/pdf"}));
    const blank=put(box,"button","Save blank IRS Schedule K-1");
    blank.onclick=()=>save("blank",()=>TaxPdf.blankK1(data));
    put(box,"p","For computer entries, use a licensed local installation of "+policy.k1Print+". This creates only the K-1 pages. Print at actual size and check every page.");
    const check=label=>{
      const input=put(put(box,"label",label),"input","");
      input.type="checkbox";input.autocomplete="off";
      return input;
    };
    const compared=check("I compared the entries with the books and statements.");
    const authorized=check("I can save private copies for all partners on this device.");
    const button=put(box,"button","Save all federal K-1 print pages");
    const status=put(box,"p","");
    status.setAttribute("role","status");
    let busy=false, revision=0;
    function refresh() {
      revision++;
      status.textContent="";
      button.disabled=busy || !compared.checked || !authorized.checked;
    }
    compared.onchange=authorized.onchange=refresh;
    refresh();
    button.onclick=async()=>{
      const current=revision;
      if(button.disabled) return;
      busy=button.disabled=true;
      status.textContent="Checking the local font and each entry…";
      try {
        const bytes=await TaxPdf.paperK1(data,docs,attachments,{
          destination:"1065",plan,compared:compared.checked,authorized:authorized.checked});
        if(box.isConnected && current===revision) {
          status.textContent="";
          save("private-print",()=>bytes);
        }
      } catch(e) {
        if(box.isConnected && current===revision) status.textContent=e.message;
      } finally {
        busy=false;
        button.disabled=!compared.checked || !authorized.checked;
      }
    };
  }

  function mount(box,data,docs,identified,payments,put,print,attachments,download) {
    const outstanding=openItems(data,docs,identified);
    const {filingCenter:center,partnershipFiling:policy,year}=data.assembly;
    const title="Finish this LLC’s returns";
    put(box,"h3",title);
    put(box,"p","These copies have not been submitted here. Complete the items below in the guide or on the originals. Confirm any separate disclosures and keep proof for each agency. Mailing instructions cover original returns by regular USPS only.");
    const cards=put(box,"div","");
    cards.className="print-columns";
    for(const form of ["1065","CA568"]) {
      const federal=form==="1065";
      const item=federal?{title:"Form 1065",agency:"IRS"}:{title:"Form 568",agency:"California"};
      const card=put(cards,"div","");
      card.dataset.form=form;
      put(card,"strong",item.agency+" · "+item.title);
      const list=put(card,"ul","");
      for(const step of outstanding[form]) put(list,"li",step);
      if(!outstanding[form].length) put(list,"li","Verify all final entries, required attachments, signatures and dates.");
      put(card,"p",federal?
        "Check all required returns for calendar year "+year+", including information, income, employment and excise returns. At least "+policy.requiredReturns+" returns or more than "+policy.maxPaperPartners+" partners generally triggers the e-file requirement.":
        "California requires e-filing for software-prepared LLC returns unless a waiver applies. A federal decision does not cover California.");
      const links=federal?[["IRS requirements",policy.instructions],["IRS mailing directory",center.directory]]:
        [["FTB waiver",policy.waiver],["FTB instructions",data.payments[0].instructions]];
      for(const [label,url] of links) {
        const link=put(card,"a",label+" ↗");
        link.href=url;link.rel="noreferrer noopener";link.target="_blank";
      }
      if(!identified || (federal && !filingCenter(data))) continue;
      const choices=[["","Choose…"],["sent","Already sent"]];
      if(!federal || data.centerChoice==="electronic") choices.push(["electronic","File electronically"]);
      if(!federal) choices.push(["waiver","Paper · FTB waiver confirmed"]);
      else if(data.centerChoice==="paper") {
        const basis=PartnershipPaper.check(data);
        put(card,"p",basis.note);
        choices.push(basis.plan==="below"?["below","Paper · count reviewed"]:["waiver","Paper · IRS waiver confirmed"],
          ["required","E-file required or eligibility unresolved"]);
      }
      const method=federal?null:payments.querySelector('[data-form="CA568"] select');
      const select=put(put(card,"label","Filing plan"),"select","");
      select.autocomplete="off";
      for(const [value,label] of choices) put(select,"option",label).value=value;
      const output=put(card,"div","");
      output.setAttribute("aria-live","polite");
      function update() {
        output.replaceChildren();
        if(!select.value) return;
        const info=route(data,docs,form,select.value,method?.value);
        if(info.stop) put(output,"p",info.stop);
        else {
          if(federal && info.address && !outstanding[form].length)
            paperOptions(output,data,docs,attachments,select.value,put,download);
          PaperReview.confirm(output,data,item,info,title,put,print);
        }
      }
      select.onchange=update;
      method?.addEventListener("change",update);
    }
  }
  return {openItems,route,mount};
})();
