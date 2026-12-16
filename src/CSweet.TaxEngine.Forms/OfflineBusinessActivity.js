// Schedule K line 20c and K-1 box 20. The distributive shares for one
// ordinary trade must tie to both the business and each member's box 1.
// Neither code 14C nor California receipts establish those shares.
const BusinessActivity=(()=>{
  function totals(data) {
    const rule=data.assembly.businessActivity, form=data.lines["1065"];
    if(rule?.method!=="single-ordinary-trade-v1" || data.assembly.year!==data.partnershipReview.year ||
        data.members.length!==form.members) throw Error("Check the business activity edition and partners.");
    const gross=form[rule.income], costs=form[rule.deductions], net=form[rule.ordinary];
    const rows=data.members.map((_,i)=>data.lines[memberCopy("K1",i)][rule.memberOrdinary]);
    if(![gross,costs,net,...rows].every(Number.isSafeInteger) || gross<0 || costs<0 ||
        gross-costs!==net || rows.reduce((sum,n)=>sum+n,0)!==net)
      throw Error("Recheck Form 1065 income, deductions and all K-1 box 1 amounts.");
    return {gross,costs,rows};
  }
  function proposal(data) {
    const {gross,costs,rows}=totals(data);
    const interests=directInterests(data);
    if(interests.some(row=>!row || row[0]!==row[1])) return null;
    // No rounding or residual allocation without the taxpayer's records.
    const amounts=interests.map(([pct])=>gross*pct/10000);
    return amounts.every((value,i)=>Number.isSafeInteger(value) &&
      value-rows[i]===costs*interests[i][0]/10000) ? amounts : null;
  }
  function reconcile(data,amounts) {
    const {gross,costs,rows}=totals(data);
    if(!Array.isArray(amounts) || amounts.length!==rows.length)
      throw Error("Review each partner’s code AJ allocation.");
    const interests=directInterests(data);
    let income=0, deductions=0;
    rows.forEach((net,i)=>{
      const value=amounts[i];
      if(!Number.isSafeInteger(value) || value<0 || value>gross || value<net)
        throw Error("Check gross income and box 1 for member "+(i+1)+".");
      const share=interests[i];
      if(share && share[0]===share[1]) {
        const withinDollar=(total,n)=>n>=Math.floor(total*share[0]/10000) && n<=Math.ceil(total*share[0]/10000);
        if(!withinDollar(gross,value) || !withinDollar(costs,value-net))
          throw Error("Check the fixed interest for member "+(i+1)+". Review special allocations separately.");
      }
      income+=value;
      deductions+=value-net;
    });
    if(income!==gross || deductions!==costs)
      throw Error("The code AJ totals must match Form 1065 lines 8 and 22.");
  }
  // These gross amounts answer different questions. Require evidence for
  // a difference without deciding how to allocate it from an ownership rate.
  function nonfarm(data) {
    const rule=data.assembly.nonfarmAllocation;
    if(rule?.method!=="review-gross-shares-v1") throw Error("Check the nonfarm allocation edition.");
    return verifyNonfarmEarnings(data);
  }
  function reviewGross(data,amounts,confirmed) {
    const gross=nonfarm(data);
    if(!gross || gross.every((value,i)=>value===amounts[i])) return null;
    if(!confirmed) throw Error("Check why box 14C differs from code AJ for each affected member.");
    return gross.map((value,i)=>[value,amounts[i]]);
  }
  function project(data,choice) {
    if(!choice || choice.mode==="separate") return data;
    if(choice.verified!==true || !["direct","entered"].includes(choice.mode))
      throw Error("Verify the code AJ allocations against the agreement and books.");
    const amounts=choice.mode==="direct"?proposal(data):choice.values;
    reconcile(data,amounts);
    const reviewedGross=reviewGross(data,amounts,choice.grossVerified===true);
    return {...data,activityShares:amounts.slice(),reviewedGross};
  }
  function codes(data,i) {
    const rule=data.assembly.businessActivity, entries={};
    const put=([code,value],marker,reference)=>{entries[code]=marker;entries[value]=reference;};
    if(data.statements.length) put(rule.first,"Z*","STMT");
    if(data.activityShares) put(data.statements.length?rule.second:rule.first,rule.marker,rule.reference);
    if(data.obligations?.[i].items.length) {
      const policy=data.assembly.obligations;
      const slot=[rule.first,rule.second,policy.third][Number(!!data.statements.length)+Number(!!data.activityShares)];
      put(slot,policy.marker,policy.reference);
    }
    return entries;
  }
  function page(data,person,i) {
    const {year,businessActivity:rule}=data.assembly, summary=i===null;
    const gross=summary?data.lines["1065"][rule.income]:data.activityShares[i];
    const net=summary?data.lines["1065"][rule.ordinary]:data.lines[memberCopy("K1",i)][rule.memberOrdinary];
    const pay=summary?data.lines["1065"]["10"]:data.lines[memberCopy("K1",i)]["4c"];
    return statement(year,rule,person,i,gross,net,pay);
  }
  function statement(year,rule,person,i,gross,net,pay) {
    const summary=i===null, company=person?.company, partner=summary?null:person?.members[i];
    const details=[company?"Partnership · "+company.name+" · EIN "+displayEin(company.ein):
      "Partnership _____________________________________   EIN __________________"];
    if(!summary) details.push(partner?"Partner · "+partner.name+" · ID "+partner.ssn:
      "Partner "+(i+1)+" _____________________________________   ID __________________");
    details.push("Section 461(l) · Excess business loss limitation",
      summary?"Totals for the partnership's business activity.":
        "Your distributive share of business activity. Do not add these amounts to box 1.");
    const rows=[["Aggregate business gross income or gain",gross],["Aggregate business deductions",gross-net],
      [summary?"Ordinary business income (loss) · Line 23":"Ordinary business income (loss) · Box 1",net]];
    if(pay) rows.push([summary?"Guaranteed payments · Line 10 (reference only)":"Guaranteed payments · Box 4c (reference only)",pay]);
    return {id:summary?rule.entity:memberCopy(rule.member,i),year,identified:!!company,
      memberIndex:i,memberId:partner?.ssn,
      title:summary?"Schedule K · Business activity totals":"Partner's business activity",
      subtitle:year+(summary?" Form 1065 · Schedule K, line 20c":" Schedule K-1 (Form 1065) · Box 20")+" · Code AJ",
      details,rows};
  }
  // Rebuild from the identity actually being exported. A private member ZIP
  // must never carry the partnership summary or a sibling's disclosure.
  function verify(data,docs,pages) {
    if(!data.business) return;
    const plan=data.assembly.unrecognizedBalances;
    if(plan?.method!=="verified-zero-704c-v1") throw Error("Check the section 704(c) edition.");
    for(const i of data.members.keys()) for(const form of ["K1","CAK1"]) {
      const entries=docs[memberCopy(form,i)];
      if(!entries) continue;
      for(const key of plan[form]) {
        const values=entries.filter(e=>e.key===key);
        if(data.zero704===true ? values.length!==1 || values[0].value!=="0" : values.length!==0)
          throw Error("Check both section 704(c) balances for member "+(i+1)+".");
      }
    }
    const rule=data.assembly.businessActivity, pending=pages.filter(p=>p.id===rule.entity || p.id.startsWith(rule.member+"-"));
    const live=!!data.activityShares;
    if(live) {
      reconcile(data,data.activityShares);
      const expected=reviewGross(data,data.activityShares,true);
      if(JSON.stringify(data.reviewedGross)!==JSON.stringify(expected))
        throw Error("Recheck the box 14C and code AJ comparison.");
    }
    PartnerObligations.verify(data,docs,pages);
    function check(entries,i) {
      const field=key=>entries.find(e=>e.key===key)?.value;
      const entity=i===null;
      const expected=entity?{}:codes(data,i);
      if(!entity) for(const key of [...rule.first,...rule.second,...data.assembly.obligations.third]) {
        if(entries.filter(e=>e.key===key).length!==(expected[key]?1:0) || field(key)!==expected[key])
          throw Error("Check each box 20 code and statement reference.");
      }
      if(!live) return;
      const us=data.lines[entity?"1065":memberCopy("K1",i)];
      const earnings=data.assembly.nonfarmEarnings;
      const key=entity?earnings.totalGross:earnings.gross;
      if(field(key)!==(us[key]===undefined?undefined:String(us[key])))
        throw Error("Check the box 14C amounts against the reviewed K-1s.");
      for(const key of entity?[rule.income,rule.deductions,rule.ordinary,"10"]:[rule.memberOrdinary,"4c"])
        if(us[key]!==undefined && field(key)!==String(us[key])) throw Error("Check the amounts on the code AJ statement.");
      const ein=field("ein")?.replace("-","");
      const name=entity?field("name"):field("company")?.split("\n")[0];
      const member=entity?null:{name:field("member")?.split("\n")[0],ssn:field("ssn")};
      if(!!name!==!!ein || (!entity && (!!member.ssn!==!!ein || !!member.name!==!!ein)))
        throw Error("Check the identifying information on the code AJ statement.");
      const person=ein?{company:{name,ein},members:{[i]:member}}:null;
      const target=page(data,person,i), pos=pending.findIndex(p=>p.id===target.id);
      if(pos<0 || JSON.stringify(pending[pos])!==JSON.stringify(target))
        throw Error("Missing or mismatched business activity statement for "+target.id+".");
      pending.splice(pos,1);
    }
    if(docs["1065"]) check(docs["1065"],null);
    for(const i of data.members.keys()) {
      const entries=docs[memberCopy("K1",i)];
      if(entries) check(entries,i);
      else if(live && docs["1065"]) throw Error("A partner’s code AJ statement is missing.");
    }
    if(pending.length) throw Error("Unexpected business activity statement.");
  }
  function mount(box,data,put,money) {
    const {gross,costs,rows}=totals(data), direct=proposal(data);
    put(box,"h3","Federal K-1 · Box 20 code AJ");
    put(box,"p","Check each partner’s share of business income and deductions for the excess business loss limit, even if the LLC made a profit. Use the books and allocation agreement, and review special allocations separately. Box 14C and California receipts serve different purposes.");
    put(box,"p","Form 1065 · Gross income "+money(gross)+" · Deductions "+money(costs)+". Enter gross income in whole dollars. Deductions equal gross income less box 1. Check guaranteed payments separately in box 4c.");
    const mode=put(put(box,"label","How are the amounts allocated? "),"select","");
    mode.id="activityMode";
    mode.autocomplete="off";
    put(mode,"option","Complete statements separately").value="separate";
    if(direct) put(mode,"option","Review the fixed percentage split").value="direct";
    put(mode,"option","Enter verified amounts").value="entered";
    const group=put(box,"fieldset","");
    put(group,"legend","Partner allocations");
    const inputs=data.members.map((alias,i)=>{
      const row=put(group,"div","");
      row.className="allocation";
      const label=put(row,"label","Member "+(i+1)+" · "+alias+" · Code AJ gross income ");
      const input=put(label,"input","");
      input.id="activityGross"+i;
      input.inputMode="numeric"; input.autocomplete="off";
      const result=put(row,"p","");
      result.id="activitySummary"+i;
      input.setAttribute("aria-describedby",result.id);
      return {input,result};
    });
    const nonfarmAmounts=nonfarm(data);
    const warning=put(group,"div","");
    warning.id="grossComparison";
    put(warning,"strong","Review the differences before continuing");
    put(warning,"p","Check the nonfarm self-employment worksheet, guaranteed payments, books and allocation agreement. If box 14C is wrong, correct the member in TaxPrep and regenerate the LLC and any affected personal return.");
    const link=put(warning,"a","Form 1065 instructions · Line 14c");
    link.href=data.assembly.nonfarmAllocation.source;link.target="_blank";link.rel="noopener noreferrer";
    const separate=put(put(warning,"label","I checked each difference and the records support both amounts."),"input","");
    separate.type="checkbox";separate.id="grossVerified";
    const total=put(group,"p","");
    total.setAttribute("role","status");
    const verified=put(put(group,"label","I verified the gross income and deductions for every member of this single ordinary trade. No other business income, gains or separately stated deductions need to be included. "),"input","");
    verified.type="checkbox";
    verified.id="activityVerified";
    function amounts() {
      return inputs.map(({input})=>/^(0|[1-9][0-9]{0,10})$/.test(input.value)?Number(input.value):NaN);
    }
    function update(reset) {
      group.hidden=mode.value==="separate";
      verified.checked=false;
      inputs.forEach(({input},i)=>{
        input.readOnly=mode.value==="direct";
        if(reset) input.value=input.readOnly?String(direct[i]):"";
      });
      const values=amounts();
      separate.checked=false;
      warning.hidden=true;
      inputs.forEach(({result},i)=>{
        const valid=Number.isSafeInteger(values[i]) && values[i]>=rows[i];
        result.textContent="Box 1 "+money(rows[i])+" · Deductions "+(valid?money(values[i]-rows[i]):"Check gross income");
        if(valid && nonfarmAmounts && nonfarmAmounts[i]!==values[i])
          put(result,"strong","Box 14C "+money(nonfarmAmounts[i])+" differs from code AJ gross "+money(values[i]));
      });
      try {
        reconcile(data,values);
        warning.hidden=!nonfarmAmounts || nonfarmAmounts.every((n,i)=>values[i]===n);
        total.textContent="The code AJ totals match Form 1065 lines 8, 22 and 23.";
        verified.disabled=false;
      } catch(error) {
        total.textContent=error.message;
        verified.disabled=true;
      }
    }
    mode.onchange=()=>update(true);
    inputs.forEach(({input})=>input.oninput=()=>update(false));
    return {read:base=>project(base,{mode:mode.value,values:amounts(),verified:verified.checked,grossVerified:separate.checked}),
      reset(){mode.value="separate";update(true);}};
  }
  return {mount,project,page,codes,verify,nonfarm,statement};
})();
