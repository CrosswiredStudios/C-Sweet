// The owner decides whether to use an exception. Only the Schedule K checkbox
// enters the entity return. Each notice stays with its own recipient.
const PartnerNotice=(()=>{
  function rules(data) {
    const review=partnershipReview(data), policy=review.partnerNotice;
    if(policy?.method!=="domestic-small-v1" || !policy.extendedLast?.startsWith((review.year+1)+"-") ||
       !policy.notice?.length) throw Error("Regenerate the kit with the reviewed Schedule K-3 questions.");
    return policy;
  }
  const marked=docs=>docs["1065"]?.some(e=>e.key==="K16b");
  function apply(data,docs,answers,add) {
    if(answers===undefined) return;
    if(marked(docs)) throw Error("Check the Schedule K-2 exception choice.");
    validate(data,docs,answers);
    add("1065","K16b",true);
  }
  function validate(data,docs,answers) {
    rules(data);
    if(!answers || !["small","domestic"].includes(answers.route))
      throw Error("Check the Schedule K-2 exception choice.");
    if(answers.route==="small" && (!checkedBooks(data) ||
       !docs["1065"].some(e=>e.key==="scheduleB4Yes") || docs["1065"].some(e=>e.key==="scheduleB4No")))
      throw Error("The small partnership exception requires a verified Yes to Schedule B question 4 in this guide.");
    if(answers.scope!==true || answers.cutoff!==true)
      throw Error("Confirm the partnership facts and the Schedule K-3 request cutoff.");
    const rows=answers.partners;
    if(!Array.isArray(rows) || rows.length!==data.members.length ||
        rows.length!==data.lines["1065"].members || rows.length<2)
      throw Error("Review the entire Schedule K-3 roster.");
    for(const [i,alias] of data.members.entries()) {
      const row=rows[i];
      if(row?.member!==alias || !docs[memberCopy("K1",i)])
        throw Error("Check the Schedule K-3 review against each member.");
      if(row.request==="early")
        throw Error(alias+" requested information on or before the cutoff. Review the required K-2 and K-3 sections and furnish the requested K-3 separately.");
      if(row.request==="late")
        throw Error(alias+" requested information after the cutoff. A filing exception may still apply. Provide the requested K-3 within one month of the request and review separately.");
      if(row.request!=="none" || !["sent","attach"].includes(row.delivery))
        throw Error("Review the Schedule K-3 request and timely notice for "+alias+".");
    }
  }
  function page(data,person,i) {
    if(!Number.isInteger(i) || !data.members[i] || (person && (!person.company?.name || !person.members[i]?.name)))
      throw Error("Choose a member for the Schedule K-3 notice.");
    return noticePage(data,person?.company.name,person?.members[i].name,i);
  }
  function noticePage(data,company,name,i) {
    const policy=rules(data), year=data.partnershipReview.year;
    const blank="____________________________________";
    return {id:memberCopy("K3Notice",i),year,identified:!!company && !!name,memberIndex:i,notice:true,
      title:"Schedule K-3 notice",subtitle:year+" Schedule K-1 (Form 1065) · Partner copy",
      details:["Partnership · "+(company||blank),"Partner · "+(name||blank),
        ...policy.notice],rows:[]};
  }
  function delivery(data) {
    const plan=data.assembly.memberDelivery;
    if(plan?.method!=="individual-k1-delivery-v1" || data.assembly.year!==data.partnershipReview.year)
      throw Error("Check the partner delivery edition.");
    return plan;
  }
  // Only copy the names from this partner's reconciled K-1. The roster,
  // the tax IDs and the contact details never go to the notice renderer.
  function recipient(data,docs,i) {
    if(!Number.isInteger(i) || i<0 || i>=data.members.length) throw Error("Choose a member from the roster.");
    const read=(id,key)=>{
      const rows=docs[id]?.filter(row=>row.key===key);
      if(rows?.length!==1 || !rows[0].value?.trim()) throw Error("Complete the LLC and partner identities first.");
      return rows[0].value;
    };
    const k1=memberCopy("K1",i), company=read("1065","name"), name=read(k1,"member").split("\n")[0];
    const ssn=read(k1,"ssn"), ein=displayEin(read("1065","ein").replace("-",""));
    validateSSN(ssn,new Set());
    if(!name.trim() || read(k1,"company").split("\n")[0]!==company || read(k1,"ein")!==ein)
      throw Error("Match the company on the partner copy to Form 1065.");
    return {read,company,name,ssn,ein};
  }
  function enclosures(data,docs,answers,i) {
    delivery(data);
    if(!marked(docs)) throw Error("Confirm Schedule K line 16b first.");
    validate(data,docs,answers);
    const {company,name}=recipient(data,docs,i);
    const pages=memberInstructions(data,i);
    if(answers.partners[i].delivery==="attach") pages.push(noticePage(data,company,name,i));
    return pages;
  }
  // A planned election never produces a notice asserting it was made.
  function election(data,docs,i,request) {
    const plan=delivery(data), year=data.assembly.year;
    if(request?.filed!==true || request?.authorized!==true || !docs.B2 ||
        !docs["1065"].some(row=>row.key==="scheduleB33Yes") ||
        docs["1065"].some(row=>row.key==="scheduleB33No"))
      throw Error("Confirm the filed election and recipient before saving a notice.");
    const {read,company,name,ssn,ein}=recipient(data,docs,i);
    if(read("B2","name")!==company || read("B2","ein")!==ein ||
       read("B2","total3")!==String(data.members.length) || read("B2","partner"+i)!==name ||
       read("B2","ssn"+i)!==dashed(ssn) || read("B2","type"+i)!=="I")
      throw Error("Match this member to the filed Schedule B-2.");
    return {id:memberCopy("B2Notice",i),year,identified:true,notice:true,memberIndex:i,
      title:"Partnership audit election notice",subtitle:year+" Form 1065 · Schedule B-2 · Partner copy",
      details:["Partnership · "+company,"Partner · "+name,...plan.electionText],rows:[]};
  }

  function electionPanel(box,data,docs,put,download) {
    const plan=delivery(data);
    const panel=put(box,"details","");
    panel.id="electionNotices";
    put(panel,"summary","After filing · Notify partners of the election");
    put(panel,"p","Only use this after the LLC has made the election on its timely filed Form 1065 with Schedule B-2. Notify every partner within "+
      plan.notifyDays+" days of the election. Check earlier deliveries and keep proof. Saving a notice does not send it.");
    const source=put(panel,"a","Partner notification rule");
    source.href=plan.electionRule;
    source.target="_blank";source.rel="noreferrer noopener";
    const choice=put(put(panel,"label","Recipient"),"select","");
    choice.autocomplete="off";
    put(choice,"option","Choose a member").value="";
    data.members.forEach((alias,i)=>put(choice,"option","Member "+(i+1)+" · "+alias).value=String(i));
    function checkbox(label) {
      const field=put(put(panel,"label",label),"input","");
      field.type="checkbox";field.autocomplete="off";
      return field;
    }
    const filed=checkbox("I checked the filed election, year, LLC and roster against these forms.");
    const authorized=checkbox("I verified this recipient still needs notice and I can prepare this private copy.");
    const save=put(panel,"button","Save election notice");
    const refresh=()=>save.disabled=!choice.value || !filed.checked || !authorized.checked;
    const reset=()=>{filed.checked=authorized.checked=false;refresh();};
    choice.onchange=reset;
    filed.onchange=authorized.onchange=refresh;
    reset();
    save.onclick=()=>{
      if(!box.contains(panel) || save.disabled) return;
      const i=Number(choice.value), request={filed:filed.checked,authorized:authorized.checked};
      download(data.assembly.year+"-"+memberCopy("B2Notice",i)+".pdf",()=>TaxPdf.electionNotice(data,docs,i,request));
      choice.value="";
      reset();
    };
  }
  function mount(data,section,put) {
    if(!data.business) return null;
    const policy=rules(data), year=data.partnershipReview.year;
    const select=(box,id,label,options)=>{
      const input=put(put(box,"label",label),"select","");
      input.id=id;input.autocomplete="off";
      for(const [value,text] of options) put(input,"option",text).value=value;
      return input;
    };
    const confirm=(box,id,text)=>{
      const field=put(box,"label",text);
      const input=put(field,"input","");
      input.type="checkbox";input.id=id;input.autocomplete="off";
      field.prepend(input);
      return input;
    };
    put(section,"h3","Schedule K · K-2 filing exception");
    put(section,"p","Review line 16b and the Schedule K-3 notice for each partner. This review covers domestic LLCs with no foreign activity and no requests. Complete other cases separately.");
    const options=[["manual","Complete separately"],["domestic","Domestic filing exception"]];
    if(checkedBooks(data)) options.push(["small","Small partnership · Schedule B question 4 Yes"]);
    const route=select(section,"k3Route","Exception review",options);
    const panel=put(section,"div","");
    const scope=confirm(panel,"k3Scope",policy.scope);
    put(panel,"p","Check all requests for "+year+", including standing requests. The cutoff is one month before the actual Form 1065 filing date. For a calendar year with an extension the latest cutoff is "+policy.extendedLast+". Verify the applicable date and any relief separately.");
    const cutoff=confirm(panel,"k3Cutoff","I verified the applicable cutoff and checked all requests through today. I will recheck at filing.");
    put(panel,"p","Every partner must receive notice by the time their K-1 is furnished. If a K-1 already went out without timely notice, complete this review separately. Keep evidence of delivery. Downloading a copy sends nothing.");
    const partners=data.members.map((alias,i)=>{
      const group=put(panel,"fieldset","");put(group,"legend",alias);
      const request=select(group,"k3Request"+i,"Schedule K-3 request",[
        ["","Choose…"],["none","No request"],["early","On or before cutoff"],["late","After cutoff"]]);
      const delivery=select(group,"k3Delivery"+i,"Notice status",[
        ["","Choose…"],["sent","Already received on time"],["attach","Will accompany the first K-1 before or at filing"]]);
      const note=put(group,"p","");note.setAttribute("role","status");
      const change=()=>{
        delivery.value="";
        delivery.parentElement.hidden=request.value!=="none";
        note.textContent=request.value==="late"?"Review separately. Provide the requested K-3 within one month of the request.":
          request.value==="early"?"Review required K-2 and K-3 sections separately.":"";
      };
      request.onchange=change;
      return {read:()=>({member:alias,request:request.value,delivery:delivery.value}),
        reset(){request.value="";change();}};
    });
    function clear() {
      panel.hidden=route.value==="manual";
      scope.checked=cutoff.checked=false;
      for(const item of partners) item.reset();
    }
    route.onchange=clear;
    for(const id of ["scheduleBMode","b4","scheduleBScope"]) {
      document.getElementById(id)?.addEventListener("change",clear);
    }
    return {reset(){route.value="manual";clear();},
      read:()=>route.value==="manual"?undefined:{route:route.value,scope:scope.checked,cutoff:cutoff.checked,
        partners:partners.map(item=>item.read())}};
  }
  function result(data,docs,answers,person,box,put,download) {
    if(!marked(docs)) {
      put(box,"p","Complete Schedule K line 16, K-2, K-3 and any required notices separately.");
      return;
    }
    put(box,"h3","Schedule K line 16b · "+(answers.route==="small"?"Small partnership":"Domestic filing exception"));
    put(box,"p","Check line 16b on page 5. The partner notices are separate from the entity return. No Schedule K-3 is attached. Check for new requests before filing. Keep these review copies private.");
    for(const [i,row] of answers.partners.entries()) {
      put(box,"p",row.member+(row.delivery==="sent"?" · Notice already received. Retain proof.":" · Provide notice with the initial K-1 and retain proof."));
      const button=put(box,"button","Save K-3 notice draft · "+row.member);
      button.onclick=()=>download(yearName(data,i),()=>TaxPdf.noticePdf(page(data,person,i)));
    }
  }
  function yearName(data,i) {
    return data.partnershipReview.year+"-"+memberCopy("K3Notice",i)+"-review.pdf";
  }
  return {apply,mount,marked,page,result,enclosures,election,electionPanel};
})();
