// Section 448(d)(3), nonfarm partnerships. Reviewed classifications are
// deliberately independent of passive activity, self-employment and item G.
const CashMethod = (() => {
  const percent = points => (points / 100) + "%";
  function allocation(data) {
    if(!data.business) return null;
    const b=data.lines["1065"], loss=-b["23"];
    if(loss<=0) return null;
    const rules=data.assembly.cashLoss;
    if(rules?.method!=="current-nonfarm-fixed-v1" || !Number.isInteger(rules.limitBasisPoints) ||
        rules.limitBasisPoints<=0 || rules.limitBasisPoints>=10000 || !Number.isSafeInteger(loss) ||
        b.members!==data.members.length || data.members.length<2)
      throw Error("Check the edition and roster for the cash method loss test.");
    if(!checkedBooks(data)) return {manual:true};
    const [opening,closing]=rules.lossPercent;
    let dollars=0, total=0;
    const shares=data.members.map((alias,i)=>{
      const row=data.lines[memberCopy("K1",i)], value=row?.[opening], amount=-row?.["1"];
      const points=Math.round(value*100);
      // Use fixed interests before whole-dollar rounding, including zero-dollar shares.
      if(!Number.isInteger(points) || points<0 || points>10000 || points/100!==value ||
          row[closing]!==value || !Number.isSafeInteger(amount) || amount<0 ||
          Math.abs(loss*points-amount*10000)>5000)
        throw Error("Recheck the fixed loss percentages and box 1 for every member.");
      total+=points;
      dollars+=amount;
      return {alias,points};
    });
    if(total!==10000 || dollars!==loss) throw Error("Reconcile all members to the federal loss.");
    return {shares,limit:rules.limitBasisPoints};
  }
  function verify(data,person) {
    const test=allocation(data);
    if(!test) return;
    if(test.manual) {
      if(person?.company?.method==="cash")
        throw Error("Add verified cash books and each member’s fixed loss share before using the cash method for a loss. Otherwise complete the method and section 448 review separately.");
      return;
    }
    const review=data.cashReview;
    if(review?.scope!=="current" || !Array.isArray(review.roles) || review.roles.length!==test.shares.length)
      throw Error("Verify the current-year section 448 facts or use separate preparation.");
    let included=0;
    for(const [i,{points}] of test.shares.entries()) {
      const answer=review.roles[i];
      if(answer==="limited") included+=points;
      else if(answer!=="other" && answer!=="exception")
        throw Error("Check the section 448 classification for member "+(i+1)+".");
    }
    if(included>test.limit)
      throw Error(percent(included)+" of losses exceeds "+percent(test.limit)+". Stop this cash-method return. Review the syndicate rules, accounting method and any timely prior-year election separately.");
    return included;
  }
  function mount(parent,data,put) {
    const test=allocation(data);
    if(!test) return;
    const panel=put(parent,"fieldset","");
    put(panel,"legend","Cash method · Section 448 loss test");
    if(test.manual) {
      put(panel,"p","Complete the loss allocation test separately. To use cash accounting here, add reconciled books and fixed member terms to the LLC case and regenerate the kit.");
      return;
    }
    put(panel,"p","For this nonfarm business, check the federal loss before the business interest limit. Exclude gains and losses from capital asset sales and sales of business property under section 1221(a)(2). Stop if the result differs from line 23 or the loss allocations differ from item J.");
    put(panel,"p","Verify each interest under sections 461(k)(4) and 1256(e)(3)(C). Check active management, qualifying family relationships and prior management. A passive loss, an LLC title or a blank self-employment amount cannot decide this question.");
    function choice(label,options) {
      const control=put(put(panel,"label",label),"select","");
      control.autocomplete="off";
      put(control,"option","Choose…").value="";
      for(const [value,text] of options) put(control,"option",text).value=value;
      return control;
    }
    const scope=choice("Loss and allocation source",[
      ["current","I verified the current-year loss and fixed shares. No prior-year election applies."],
      ["manual","Prior-year election, other facts or unsure"]
    ]);
    const roles=test.shares.map(({alias,points},i)=>choice("Member "+(i+1)+" · "+alias+" · "+percent(points),[
      ["limited","Limited partner or limited entrepreneur"],
      ["exception","Verified management exception"],
      ["other","Neither limited category applies"]
    ]));
    const status=put(panel,"p","");
    status.setAttribute("role","status");
    const read=()=>({scope:scope.value,roles:roles.map(c=>c.value)});
    function update() {
      if(!scope.value) {
        status.textContent="More than "+percent(test.limit)+" allocated to the limited categories stops this cash-method review.";
        return;
      }
      try {
        const amount=verify({...data,cashReview:read()});
        status.textContent=percent(amount)+" counted · within the "+percent(test.limit)+" limit. Verify the other accounting method requirements separately.";
      } catch(e) {status.textContent=e.message;}
    }
    panel.addEventListener("input",update);
    return {read,reset(){scope.value="";for(const c of roles) c.value="";update();}};
  }
  return {mount,verify};
})();
