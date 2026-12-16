// Personal records only. A member's opening outside basis is never item L.
// Read the matched K-1s, then evaluate one confirmed year-end event per interest.
const MemberBasis=(()=>{
  function read(rule,us,ca,ordinary,addition) {
    const check=ok=>{if(!ok) throw Error("Recheck the distribution entries on both K-1s.");};
    check(rule?.method==="year-end-cash-v1");
    function amount(form,key,optional=false) {
      const raw=form[key];
      if(optional && raw===undefined) return 0;
      check(typeof raw==="string" && /^(0|[1-9]\d{0,10})$/.test(raw));
      return Number(raw);
    }
    let cash=0, code="", deemed=0;
    rule.slots.forEach(([key,field],i)=>{
      const value=us[key];
      if(value===undefined && us[field]===undefined) return;
      const n=amount(us,field);
      check(n>0);
      if(value===rule.debtCode) {
        check(i===0 || cash>0);
        deemed=n;
      } else {
        check(i===0 && rule.cashCodes.includes(value));
        cash=n; code=value;
      }
    });
    const total=cash+deemed;
    check(rule.stateTotals.every(k=>amount(ca,k,true)===total));
    for(const form of [us,ca]) check(amount(form,rule.withdrawn,true)===cash);
    if(!total) {
      // An omitted debt row cannot turn a known decrease into a zero distribution.
      for(const form of [us,ca]) {
        const [start,end]=rule.recourse.map(k=>amount(form,k,true));
        check(end>=start);
      }
      return null;
    }
    const same=key=>{
      const value=amount(us,key);
      check(amount(ca,key)===value);
      return value;
    };
    const [start,end]=rule.recourse.map(same);
    check(deemed===Math.max(0,start-end) && same(rule.other)===0 && rule.excluded.every(k=>same(k)===0));
    return {ordinary,addition,contributed:same(rule.contributed),increase:Math.max(0,end-start),cash,code,deemed};
  }

  function calculate(item,federal,california) {
    if(![federal,california].every(v=>typeof v==="string" && /^(0|[1-9]\d{0,7})$/.test(v))) return null;
    const {contributed,increase,ordinary,addition,cash,deemed}=item;
    function ledger(opening,adjustment) {
      // Box 1 only. Neither guaranteed pay nor SE earnings is another increase.
      const income=ordinary+adjustment;
      const before=opening+contributed+increase+income;
      const remaining=before-cash-deemed;
      // California's annual tax is added back to income, then reduces basis
      // once as a nondeductible expense. Stop if the ordering could matter.
      return {opening,contributed,increase,income,before,cash,deemed,expense:adjustment,
        excess:Math.max(0,-remaining),closing:Math.max(0,remaining-adjustment),
        covered:remaining>=adjustment};
    }
    return {federal:ledger(+federal,0),california:ledger(+california,addition)};
  }

  function mount(box,rule,item,put,money,invalidate) {
    put(box,"h4","Check the distribution against your outside basis");
    const total=item.cash+item.deemed;
    put(box,"p","Box 19 · "+(item.cash?"cash "+item.code+" "+money(item.cash)+" · ":"")+
      (item.deemed?"debt reduction "+rule.debtCode+" "+money(item.deemed)+" · ":"")+"total "+money(total));
    put(box,"p","Use the year-end calculation only for a continuing interest with one year-end cash or debt distribution. Confirm all cash contributions, debt increases and ordinary income count before it. No property, securities, other changes or suspended losses may apply.");
    const timing=put(put(box,"label","Which review applies?"),"select","");
    for(const [value,text] of [["","Choose a review"],["closing","I confirm the year-end conditions above"],
      ["separate","Different timing or facts · I verified separately that no gain or extra form applies"],
      ["stop","Unsure or additional reporting needed"]]) put(timing,"option",text).value=value;
    const panel=put(box,"div","");
    put(panel,"p","Use each prior year's closing outside basis, including your share of debt. Do not use the K-1 capital account or add beginning debt again. Enter whole dollars, including zero.");
    const fields=put(panel,"div","");fields.className="openingBasis";
    const opening=["Federal","California"].map(name=>{
      const field=put(put(fields,"label",name+" opening basis"),"input","");
      field.inputMode="numeric";field.maxLength=8;field.autocomplete="off";
      return field;
    });
    const summary=put(box,"div","");
    summary.setAttribute("aria-live","polite");
    const get=()=>calculate(item,...opening.map(x=>x.value));
    const safe=result=>result?.federal.covered && result.california.covered;
    const valid=()=>timing.value==="separate" || (timing.value==="closing" && safe(get()));
    function update(){
      panel.hidden=timing.value!=="closing";
      if(panel.hidden) opening.forEach(x=>x.value="");
      invalidate(!valid());
      summary.replaceChildren();
      if(timing.value==="stop") put(summary,"p","Stop here. Check basis immediately before each distribution and resolve any gain or extra filing requirements.");
      if(panel.hidden) return;
      const result=get();
      if(!result) {
        put(summary,"p","Enter both opening amounts as 1 to 8 digits.");
        return;
      }
      for(const [name,row] of [["Federal",result.federal],["California",result.california]]) {
        put(summary,"p",name+" · "+money(row.opening)+" opening + "+money(row.contributed)+" contributed + "+
          money(row.increase)+" debt increase + "+money(row.income)+" ordinary income = "+money(row.before)+" before decreases");
        if(row.covered) put(summary,"strong",name+" closing basis "+money(row.closing)+" after "+money(total)+
          " distributed"+(row.expense?" and "+money(row.expense)+" nondeductible annual tax":""));
        else put(summary,"strong",row.excess?name+" possible gain "+money(row.excess)+". Stop and review the return.":
          "Stop and check when California expenses reduced basis.");
      }
      if(safe(result)) put(summary,"p","Keep these closing amounts with your private records for next year. They are not sent to TaxPrep.");
    }
    for(const field of [timing,...opening]) field.oninput=update;
    update();
    return valid;
  }
  return {read,calculate,mount};
})();
