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
    if(!/^(0|[1-9]\d{0,7})(\.\d{1,2})?$/.test(value))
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
  function exclusion(input,limit) {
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
    const c=lines.CA540, a=lines.CAAdj;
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
  function settleFederal(lines,form) {
    const tax=form["11"];
    if(!tax) return;
    lines["6251"]=form;
    lines.S2={...lines.S2,"2":tax,"3":tax};
    const f=lines["1040"]={...lines["1040"],"17":tax};
    f["18"]=f["16"]+tax;
    // Schedule 8812 credit limit worksheet A. The permitted Schedule 3
    // extension payment is outside the worksheet's credit offsets.
    if(lines["8812"]) {
      const child=lines["8812"]={...lines["8812"],"13":f["18"]};
      f["19"]=f["21"]=child["14"]=Math.min(child["12"],child["13"]);
      const unused=child["12"]-child["14"];
      if(unused) {
        child["16a"]=unused;
        child["17"]=Math.min(unused,child["16b"]);
        child["27"]=Math.min(child["17"],child["20"]);
      } else {
        for(const key of ["16a","count","16b","17","18a","19","20","27"]) delete child[key];
      }
      f["28"]=child["27"]||0;
    }
    f["22"]=positive(f["18"]-f["21"]);
    f["24"]=f["22"]+(f["23"]||0);
    f["32"]=f["27a"]+f["28"]+(f["31"]||0);
    f["33"]=f["25d"]+(f["26"]||0)+f["32"];
    for(const key of ["34","35a","37"]) delete f[key];
    if(f["33"]>f["24"]) f["34"]=f["35a"]=f["33"]-f["24"];
    if(f["33"]<f["24"]) f["37"]=f["24"]-f["33"];
  }
  function settleCalifornia(lines,form) {
    const tax=form["26"];
    // A line 10 adjustment above the exemption requires the schedule
    // even when the tentative tax does not exceed the regular tax.
    if(!tax && !(form["10"] && form["21"]>form["22"])) return;
    lines.CAP=form;
    const c=lines.CA540={...lines.CA540,"61":tax};
    c["64"]=c["48"]+tax;
    for(const key of ["97","99","100","111","114","115"]) delete c[key];
    if(c["95"]>=c["64"]) c["97"]=c["99"]=c["115"]=c["95"]-c["64"];
    else c["100"]=c["111"]=c["114"]=c["64"]-c["95"];
  }
  function calculate(base,exercises,trade) {
    const rules=base.assembly.minimumTax;
    if(base.business || rules?.method!=="ordinary-income-v1" || base.lines["6251"] || base.lines.CAP ||
        base.lines["1040"]["17"] || base.lines.CA540["61"] || base.lines.S2?.["3"])
      throw Error("Start with the original personal return and a reviewed minimum tax edition.");
    const iso=spread(exercises), lines={...base.lines}, status=base.joint?"joint":"single";
    const excluded=lines.E ? exclusion(trade,rules.california.receiptsBelow) : 0;
    const us=federal(lines,base.stateOnlyScheduleA,status,rules.federal,iso);
    const ca=california(lines,status,rules.california,iso,excluded);
    if(![...Object.values(us),...Object.values(ca)].every(Number.isSafeInteger))
      throw Error("Check the minimum tax inputs and return edition.");
    settleFederal(lines,us);
    settleCalifornia(lines,ca);
    const originals={...base.originals};
    for(const doc of ["S2","6251","CAP"]) if(lines[doc] && !originals[doc]) {
      if(!base.supplemental[doc]) throw Error("Missing minimum tax form. Get a new kit.");
      originals[doc]=base.supplemental[doc];
    }
    return {data:{...base,lines,originals},us,ca,iso};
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
    let trade, receipts, income;
    if(base.lines.E) {
      put(box,"p","For California Schedule P line 17, review all owned trades or businesses, including qualifying rentals and both spouses’ shares. Combine gross receipts after returns and allowances. Include only your proportional share of each entity’s receipts. Check the taxable amount separately from Schedule E net income and federal QBI.");
      const group=put(box,"fieldset","");
      put(group,"legend","California business exclusion");
      trade=put(put(group,"label","Taxable business income"),"select","");
      trade.id="amtTrade";
      for(const [value,label] of [["","Choose after review"],["none","None or zero after losses"],["owned","Positive income"]])
        put(trade,"option",label).value=value;
      receipts=input(group,"amtReceipts","Combined gross receipts");
      income=input(group,"amtIncome","Taxable business income · whole dollars","numeric");
      put(box,"p","Enter the income only if receipts are below "+money(rules.receiptsBelow)+". Stop if the classification, exclusion or adjustments are uncertain.");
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
      return calculate(base,exercises,trade && {kind:trade.value,receipts:receipts.value,income:income.value});
    }
    function update() {
      detail.hidden=!options.checked;
      if(!options.checked) {
        entries.length=0;
        rows.replaceChildren();
      } else if(!entries.length) add();
      if(trade) {
        receipts.parentElement.hidden=trade.value!=="owned";
        if(receipts.parentElement.hidden) receipts.value="";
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
      if(us["11"] && data.kids) put(result,"p","Revised child credit "+money(data.lines["1040"]["19"])+" · Refundable portion "+money(data.lines["1040"]["28"]));
      changed(data);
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
    return {read, reset() {
      options.checked=false;
      if(trade) trade.value="";
      update();
    }};
  }
  return {calculate,mount};
})();
