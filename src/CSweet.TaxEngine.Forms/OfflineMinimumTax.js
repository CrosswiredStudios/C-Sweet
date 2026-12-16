// This script runs entirely inside the downloaded return. The input packet
// always represents regular tax. Never feed a projected packet back into it.
const MinimumTax = (() => {
  const positive=n=>Math.max(0,n);
  const portion=(amount,bps)=>Math.round(amount*bps/10000);
  function exemption(rules,status,income) {
    const row=rules[status];
    return positive(row.exemption-portion(positive(income-row.phaseout),rules.phaseoutBps));
  }
  function whole(value,field) {
    if(!/^(0|[1-9]\d{0,7})$/.test(value)) throw Error("Enter whole dollars for "+field+".");
    return Number(value);
  }
  function cents(value,field) {
    if(typeof value!=="string" || !/^(0|[1-9]\d{0,7})(\.\d{1,2})?$/.test(value))
      throw Error("Enter "+field+" in dollars and cents without commas.");
    const [d,c=""]=value.split(".");
    return Number(d)*100+Number(c.padEnd(2,"0"));
  }
  function spread(exercises) {
    let total=0;
    for(const {price,value,shares} of exercises) {
      const paid=cents(price,"box 3"), market=cents(value,"box 4");
      if(market<paid || !/^[1-9]\d{0,7}$/.test(shares)) throw Error("Verify the share count and nonnegative spread for every exercise.");
      total+=(market-paid)*Number(shares);
      if(!Number.isSafeInteger(total) || total>999999999) throw Error("The combined exercise adjustment exceeds the supported range.");
    }
    return Math.round(total/100);
  }
  // One California resident household. Require the regular return to tie to
  // the actual activity rows before offering an alternative to manual entry.
  function activities(base) {
    const {E:e,S1:s,CAAdj:a,CA540:c}=base.lines;
    const rule=base.assembly.minimumTax.california.businessExclusion;
    if(rule?.method!=="positive-schedule-e-v1" || !e || !s || base.differingBasis ||
       base.differingPrior || base.lines["8582"] || base.lines.CA3801 || base.owners.length>4 ||
       base.properties.length>3 || !(base.owners.length || base.properties.length)) return null;
    const valid=n=>Number.isSafeInteger(n) && n>=0;
    const sum=(items,key)=>items.reduce((n,row)=>n+row[key],0);
    const members=base.owners.map((alias,i)=>{
      const income=e["P"+"ABCD"[i]+base.assembly.memberMatch.scheduleE];
      const addition=base.annualShares[i]??0;
      return {alias,income,addition,net:income+addition};
    });
    const rentals=base.properties.map((alias,i)=>{
      const key="ABC"[i];
      return {alias,rent:e[key+rule.rent],net:e[key+rule.net],expenses:e[key+"20"]};
    });
    const deduction=s[rule.seDeduction]??0, addition=sum(members,"addition");
    const se=["SE-primary","SE-spouse"].reduce((n,doc)=>n+(base.lines[doc]?.["13"]??0),0);
    if(members.some(({income,addition},i)=>!valid(income) || !income ||
         income!==base.memberEarnings[i] || !valid(addition)) ||
       rentals.some(({rent,expenses,net})=>![rent,expenses,net].every(valid) || rent-expenses!==net) ||
       sum(members,"income")!==(e[rule.partnership]??0) || sum(rentals,"net")!==(e["26"]??0) ||
       sum(members,"income")+sum(rentals,"net")!==e["41"] || s["5"]!==e["41"] ||
       addition!==(a?.[rule.annualAdjustment]??0) || addition!==(c["16"]??0) || c["14"] ||
       !valid(deduction) || deduction!==se || deduction!==(s["26"]??0)) return null;
    return {members,rentals,deduction,line:rule.businessLine};
  }
  function activityTotals(plan,receipts,include,limit) {
    if(!plan || receipts.size!==plan.members.length)
      throw Error("Match and confirm each LLC member ZIP below, or use the separate totals option.");
    let gross=0, income=-plan.deduction;
    for(const [i,row] of plan.members.entries()) {
      const value=receipts.get(i);
      if(!Number.isSafeInteger(value) || value<0) throw Error("Check the California K-1 receipts.");
      gross+=value;
      income+=row.net;
    }
    if(include.length!==plan.rentals.length || plan.rentals.some((_,i)=>!["yes","no"].includes(include[i])))
      throw Error("Choose whether each rental qualifies as a trade or business for California.");
    for(const [i,row] of plan.rentals.entries()) if(include[i]==="yes") {
      gross+=row.rent*100;
      income+=row.net;
    }
    if(![gross,income].every(Number.isSafeInteger)) throw Error("Check the combined activity totals.");
    return {gross,income,excluded:gross<limit*100?positive(income):0};
  }
  function reviewedActivities(box,base,put,money,trade,limit) {
    const plan=activities(base);
    if(!plan) return null;
    put(trade,"option","Calculate from reviewed activities").value="activities";
    const receipts=new Map(), section=put(box,"div","");
    section.hidden=true;
    put(section,"h4","California Schedule P · Line "+plan.line);
    if(plan.members.length) {
      const help=put(section,"p","Income includes service payments once and any California annual tax adjustment. To use receipts from line 20c, ");
      put(help,"a","confirm each member ZIP in step 3.").href="#profile";
    }
    const rows=plan.members.map(()=>put(section,"p",""));
    const properties=put(section,"fieldset","");
    properties.hidden=!plan.rentals.length;
    put(properties,"legend","Which rentals qualify as California trades or businesses?");
    const choices=plan.rentals.map(({alias,rent,net},i)=>{
      const input=put(put(properties,"label",alias+" · Rent "+money(rent)+" · Net "+money(net)),"select","");
      input.id="amtRental"+i;
      for(const [value,label] of [["","Choose after review"],["yes","Yes, include this rental"],["no","No, exclude this rental"]])
        put(input,"option",label).value=value;
      return input;
    });
    if(plan.deduction) put(section,"p","Subtract deductible self-employment tax once · "+money(plan.deduction));
    const result=put(section,"p","");
    result.setAttribute("role","status");
    const label=put(section,"label","I verified these business classifications, income and receipts. No other business receipts or adjustments apply."+
      (plan.deduction?" The full deduction shown belongs to these businesses.":"")+
      (choices.length?" The included rentals have the same taxable income in California and the displayed rents match my exact receipts.":""));
    const confirm=put(label,"input","");
    confirm.type="checkbox";confirm.id="amtVerified";label.prepend(confirm);
    put(section,"p","If these assumptions do not fit, calculate separately and enter your verified totals.");
    function totals() {
      return activityTotals(plan,receipts,choices.map(input=>input.value),limit);
    }
    function update() {
      section.hidden=trade.value!=="activities";
      if(section.hidden) {
        for(const choice of choices) choice.value="";
        confirm.checked=false;
        return;
      }
      plan.members.forEach(({alias,net},i)=>{
        rows[i].textContent=alias.replace(":"," · ")+" · Income "+money(net)+" · "+(receipts.has(i)?
          "Receipts "+money(receipts.get(i)/100):"Waiting for a confirmed member ZIP");
      });
      try {
        const {gross,income,excluded}=totals();
        result.textContent="Household receipts "+money(gross/100)+" · Taxable business income "+money(income)+
          " · Exclusion "+money(excluded)+(gross>=limit*100?" · Receipts reached the limit.":"");
        confirm.disabled=false;
      } catch(error) {
        result.textContent=error.message;
        confirm.disabled=true;confirm.checked=false;
      }
    }
    for(const input of choices) input.oninput=()=>{confirm.checked=false;};
    return {update,read(){
      if(!confirm.checked) throw Error("Verify the California business amounts for Schedule P.");
      return {kind:"activities",receipts,include:choices.map(input=>input.value)};
    },link(i,value){
      if(value===null) receipts.delete(i);
      else receipts.set(i,value);
      confirm.checked=false;
      return trade.value==="activities";
    }};
  }
  function exclusion(base,input,limit) {
    if(input?.kind==="activities")
      return activityTotals(activities(base),input.receipts,input.include,limit).excluded;
    if(input?.kind==="none") return 0;
    if(input?.kind!=="owned") throw Error("Check your California trade or business income before continuing.");
    const receipts=cents(input.receipts,"combined business receipts");
    if(receipts>=limit*100) return 0;
    const income=whole(input.income,"California taxable business income");
    if(income>Math.round(receipts/100)) throw Error("Check taxable business income against gross receipts. Use separate guidance for other receipts.");
    return income;
  }
  function federal(lines,stateOnly,status,rules,iso) {
    const f=lines["1040"];
    // No senior deduction, capital gains, foreign credits or special taxes.
    const start=f["11b"]-f["14"];
    const taxes=lines.A && !stateOnly ? lines.A["7"] : f["12e"];
    const base=start+taxes+iso, exempt=exemption(rules,status,base);
    const net=positive(base-exempt);
    const tentative=Math.round((Math.min(net,rules.firstBand)*rules.lowBps+
      positive(net-rules.firstBand)*rules.highBps)/10000);
    return {"1a":f["14"],"1b":start,"2a":taxes,...(iso?{"2i":iso}:{}),
      "4":base,"5":exempt,"6":net,"7":tentative,"9":tentative,"10":f["16"],"11":positive(tentative-f["16"])};
  }
  function california(lines,status,rules,iso,excluded) {
    const c=lines.CA540, a=lines.CAAdj?.["30"] ? lines.CAAdj : null;
    if(a && c["13"]>rules[status].itemizedLimit)
      throw Error("Review the California itemized deduction limitation separately.");
    const adjustments=a ? {"2":Math.min(lines.A["4"],portion(c["13"],rules.medicalBps)),
      "3":a["5b"]+a["5c"],"5":a["25"]} : {"1":c["18"]};
    if(iso) adjustments["10"]=iso;
    const sum=Object.values(adjustments).reduce((a,b)=>a+b,0);
    // Restore a negative taxable amount if Form 540 line 19 was floored.
    const taxable=c["17"]-c["18"], base=taxable+sum-excluded;
    const exempt=exemption(rules,status,base), net=positive(base-exempt);
    const tentative=portion(net,rules.rateBps);
    return {...adjustments,"14":sum,"15":taxable,"17":excluded,"19":base,"21":base,
      "22":exempt,"23":net,"24":tentative,"25":c["31"],"26":positive(tentative-c["31"])};
  }
  function calculate(base,exercises,trade) {
    const rules=base.assembly.minimumTax;
    if(base.business || rules?.method!=="ordinary-income-v1" || base.lines["6251"] || base.lines.CAP ||
        base.lines["1040"]["17"] || base.lines.CA540["61"] || base.lines.S2?.["3"])
      throw Error("Start with the original personal return and a reviewed minimum tax edition.");
    const iso=spread(exercises), lines={...base.lines}, status=base.joint?"joint":"single";
    const excluded=lines.E ? exclusion(base,trade,rules.california.receiptsBelow) : 0;
    const us=federal(lines,base.stateOnlyScheduleA,status,rules.federal,iso);
    const ca=california(lines,status,rules.california,iso,excluded);
    if(![...Object.values(us),...Object.values(ca)].every(Number.isSafeInteger))
      throw Error("Check the minimum tax inputs and return edition.");
    return {data:HouseholdTax.project(base,us,ca,null),us,ca,iso};
  }
  function combinedReceipts(values) {
    const sum=values.reduce((total,value,i)=>total+cents(value,"receipts for row "+(i+1)),0);
    if(!Number.isSafeInteger(sum) || sum>9999999999) throw Error("Check the combined receipts amount.");
    return (sum/100).toFixed(2);
  }
  function receiptRows(box,base,put,input,receipts) {
    const label=put(box,"label","Add up individual receipts here");
    const itemize=put(label,"input","");
    itemize.type="checkbox";
    itemize.id="amtItemize";
    label.prepend(itemize);
    const group=put(box,"fieldset","");
    put(group,"legend","Household gross receipts");
    put(group,"p","Use the matching California K-1 (568) line 20c statement for each interest. Enter only the share for that owner. Include each receipt once. For each rental, enter your share only if it qualifies as a trade or business. Enter 0 for excluded activities or no other receipts.");
    const names=[...base.owners.map(alias=>"K-1 · "+alias),...base.properties.map(alias=>"Rental · "+alias),"All other qualifying receipts"];
    const fields=names.map((name,i)=>input(group,"amtSource"+i,name));
    const linked=new Map();
    function sync() {
      for(const [i,value] of linked) {
        const field=fields[i];
        if(!field.value) field.value=(value/100).toFixed(2);
        field.readOnly=field.value===(value/100).toFixed(2);
      }
    }
    function total() {
      for(const [i,value] of linked)
        if(cents(fields[i].value,"K-1 receipts")!==value)
          throw Error("The amount for "+names[i]+" differs from the matched member statement. Check the entry or clear the K-1 match.");
      return combinedReceipts(fields.map(field=>field.value));
    }
    let active=false;
    function update(owned) {
      label.hidden=!owned;
      if(!owned) itemize.checked=false;
      group.hidden=!itemize.checked;
      if(active!==itemize.checked || !owned) {
        for(const field of fields) {field.value="";field.readOnly=false;}
        receipts.value="";
        active=itemize.checked;
      }
      receipts.readOnly=active;
      if(active) {
        sync();
        try {receipts.value=total();} catch {receipts.value="";}
      }
    }
    function link(i,value) {
      if(value===null) {
        if(!linked.delete(i)) return false;
        if(fields[i].readOnly) fields[i].value="";
        fields[i].readOnly=false;
      } else {
        if(!Number.isSafeInteger(value) || value<0 || i>=base.owners.length) throw Error("Check the member receipts.");
        linked.set(i,value);
      }
      return active;
    }
    return {update,link,read:()=>active?total():receipts.value};
  }
  function mount(box,base,put,money,changed) {
    const rules=base.assembly.minimumTax.california;
    put(box,"h3","Alternative minimum tax");
    put(box,"p","Check Form 6251 and California Schedule P before choosing a refund. These private entries change the downloads here only. Use the revised balances below in place of the earlier estimate.");
    function input(group,id,label,mode="decimal") {
      const field=put(put(group,"label",label),"input","");
      field.id=id;
      field.autocomplete="off";
      field.inputMode=mode;
      field.maxLength=mode==="numeric"?8:11;
      return field;
    }
    let trade, receipts, sources, income, guided;
    if(base.lines.E) {
      put(box,"p","Review all trades or businesses, including qualifying rentals and both spouses’ interests. Use your share of receipts after returns and allowances. Verify taxable income separately from federal QBI.");
      const group=put(box,"fieldset","");
      put(group,"legend","California business exclusion");
      trade=put(put(group,"label","Taxable business income"),"select","");
      trade.id="amtTrade";
      for(const [value,label] of [["","Choose after review"],["none","None or zero after losses"],["owned","Enter verified totals"]])
        put(trade,"option",label).value=value;
      receipts=input(group,"amtReceipts","Combined gross receipts");
      sources=receiptRows(box,base,put,input,receipts);
      guided=reviewedActivities(box,base,put,money,trade,rules.receiptsBelow);
      income=input(group,"amtIncome","Taxable business income · whole dollars","numeric");
      put(box,"p","The exclusion applies only below "+money(rules.receiptsBelow)+" in household receipts. Stop if the classification or adjustments are uncertain.");
    }
    const label=put(box,"label","I exercised incentive stock options in "+base.assembly.year+" and held the shares at year-end.");
    const options=put(label,"input","");
    options.type="checkbox";
    options.id="amtOptions";
    label.prepend(options);
    const detail=put(box,"div","");
    put(detail,"p","Enter each Form 3921 for either spouse. Use only fully vested shares, unrestricted on exercise, all held through year-end, with the same federal and California treatment. Stop for dispositions, elections, special California options or other basis adjustments.");
    const rows=put(detail,"div",""), entries=[];
    const plus=put(detail,"button","Add exercise"), minus=put(detail,"button","Remove last exercise");
    plus.type=minus.type="button";
    minus.className="clear";
    function add() {
      const index=entries.length+1, group=put(rows,"fieldset","");
      put(group,"legend","Form 3921 · Exercise "+index);
      entries.push({price:input(group,"amtPrice"+index,"Box 3 · Price per share"),
        value:input(group,"amtValue"+index,"Box 4 · Fair market value per share"),
        shares:input(group,"amtShares"+index,"Box 5 · Shares","numeric")});
      minus.hidden=entries.length===1;
    }
    const result=put(box,"div","");
    result.className="brief";
    result.setAttribute("aria-live","polite");
    function read() {
      const exercises=options.checked ? entries.map(({price,value,shares})=>({
        price:price.value,value:value.value,shares:shares.value})) : [];
      if(options.checked && !exercises.length) throw Error("Enter each option exercise.");
      if(trade?.value==="activities") return calculate(base,exercises,guided.read());
      return calculate(base,exercises,trade && {kind:trade.value,receipts:sources.read(),income:income.value});
    }
    function update() {
      detail.hidden=!options.checked;
      if(!options.checked) {
        entries.length=0;
        rows.replaceChildren();
      } else if(!entries.length) add();
      if(trade) {
        receipts.parentElement.hidden=trade.value!=="owned";
        sources.update(trade.value==="owned");
        guided?.update();
        let eligible=false;
        try {eligible=cents(receipts.value,"receipts")<rules.receiptsBelow*100;} catch {}
        income.parentElement.hidden=!eligible;
        if(!eligible) income.value="";
      }
      result.replaceChildren();
      let projection;
      try {projection=read();}
      catch(error) {
        put(result,"p",error.message);
        changed(null);
        return;
      }
      const {data,us,ca,iso}=projection;
      if(options.checked) put(result,"p","Option adjustment "+money(iso)+". Keep each exercise and its increased AMT basis for future sales. Review potential prior-year minimum tax credits next year.");
      if(trade) put(result,"p","California business exclusion "+money(ca["17"]));
      for(const [name,doc,baseAmount,exempt,tentative,regular,tax] of [
        ["Federal Form 6251","6251",us["4"],us["5"],us["9"],us["10"],us["11"]],
        ["California Schedule P","CAP",ca["21"],ca["22"],ca["24"],ca["25"],ca["26"]]]) {
        put(result,"strong",name+" · "+(data.lines[doc]?"Included":"Worksheet only"));
        put(result,"p","Minimum tax income "+money(baseAmount)+" · Exemption "+money(exempt)+
          " · Tentative tax "+money(tentative)+" · Regular tax "+money(regular)+" · Added tax "+money(tax));
      }
      changed(projection);
    }
    box.addEventListener("input",update);
    // Adding or removing a row must also invalidate an existing print set.
    plus.onclick=()=>{add();box.dispatchEvent(new Event("input",{bubbles:true}));};
    minus.onclick=()=>{
      if(entries.length<=1) return;
      entries.pop();
      rows.lastElementChild.remove();
      minus.hidden=entries.length===1;
      box.dispatchEvent(new Event("input",{bubbles:true}));
    };
    return {read, memberReceipt(i,value) {
      const active=sources?.link(i,value);
      if(guided?.link(i,value) || active) update();
    }, reset() {
      options.checked=false;
      if(trade) trade.value="";
      update();
    }};
  }
  return {calculate,mount,cents,combinedReceipts};
})();
