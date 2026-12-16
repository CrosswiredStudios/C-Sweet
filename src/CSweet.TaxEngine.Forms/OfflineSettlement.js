// Rebuild the return once from verified regular tax, then apply the
// nonrefundable credits in worksheet order before allocating any refund.
const HouseholdTax=(()=>{
  function childCredit(base,lines,f) {
    if(!lines["8812"]?.["12"]) return;
    const rules=base.childLimits;
    const credit=lines["8812"]={...lines["8812"],"13":Math.max(0,f["18"]-(f["20"]||0))};
    f["19"]=credit["14"]=Math.min(credit["12"],credit["13"]);
    const unused=credit["12"]-credit["14"];
    if(unused) {
      // Reducing the credit limit can open Part II even when the original
      // Schedule 8812 ended in Part I. Use the verified wage and SE amounts.
      const earned=f["1z"]+["SE-primary","SE-spouse"].reduce((n,k)=>n+(lines[k]?.["3"]||0),0)-f["10"];
      const cap=rules.refundable*base.kids;
      const amount=Math.min(unused,cap);
      const excess=Math.max(0,earned-rules.floor);
      const test=Math.round(excess*rules.rateBps/10000);
      Object.assign(credit,{"16a":unused,count:base.kids,"16b":cap,"17":amount,
        "18a":earned,"19":excess,"20":test,"27":Math.min(amount,test)});
    } else {
      for(const key of ["16a","count","16b","17","18a","19","20","27"]) delete credit[key];
    }
    f["28"]=credit["27"]||0;
  }
  function federal(base,lines,form,care) {
    const tax=form["11"];
    if(!tax && !care) return;
    const f=lines["1040"]={...lines["1040"]};
    if(tax) {
      lines["6251"]=form;
      lines.S2={...lines.S2,"2":tax,"3":tax};
      f["17"]=tax;
    }
    f["18"]=f["16"]+tax;
    if(care) {
      lines["2441"]=care.us;
      if(care.us["11"]) {
        f["20"]=care.us["11"];
        lines.S3={...lines.S3,"2":f["20"],"8":f["20"]};
      }
    }
    childCredit(base,lines,f);
    f["21"]=f["19"]+(f["20"]||0);
    f["22"]=Math.max(0,f["18"]-f["21"]);
    f["24"]=f["22"]+(f["23"]||0);
    settleFederal(f);
  }
  function settleFederal(f) {
    f["32"]=f["27a"]+f["28"]+(f["31"]||0);
    f["33"]=f["25d"]+(f["26"]||0)+f["32"];
    for(const key of ["34","35a","37"]) delete f[key];
    if(f["33"]>f["24"]) f["34"]=f["35a"]=f["33"]-f["24"];
    if(f["33"]<f["24"]) f["37"]=f["24"]-f["33"];
  }
  function california(lines,form,care) {
    const tax=form["26"];
    // The ISO attachment test is independent of tax due. Section A1
    // credits also require the schedule, with a separate Part III limit.
    if(!tax && !(form["10"] && form["21"]>form["22"]) && !care?.state) return;
    lines.CAP={...form};
    const c=lines.CA540={...lines.CA540,"61":tax};
    if(care?.state) {
      lines.CA3506=care.state;
      const available=c["35"]-form["24"];
      const used=Math.min(care.state["12"],available);
      Object.assign(lines.CAP,{III1:c["35"],III2:form["24"],III3:available,
        III5a:care.state["12"],III5b:used,III5c:available-used});
      c["40"]=c["47"]=used;
      c["48"]=c["35"]-used;
    }
    settleCalifornia(c);
  }
  function settleCalifornia(c) {
    c["64"]=c["48"]+(c["61"]||0);
    for(const key of ["97","99","100","111","114","115"]) delete c[key];
    if(c["95"]>=c["64"]) c["97"]=c["99"]=c["115"]=c["95"]-c["64"];
    else c["100"]=c["111"]=c["114"]=c["64"]-c["95"];
  }
  function project(base,us,ca,care) {
    if(base.business || base.care || base.lines["2441"] || base.lines["1040"]["20"] ||
       base.lines.S3?.["8"] || base.lines.CA540["47"])
      throw Error("Start with the original personal return before other credits.");
    const lines={...base.lines}, originals={...base.originals};
    federal(base,lines,us,care);
    california(lines,ca,care);
    for(const [doc,entries] of Object.entries(lines)) {
      // Only the new settlement entries are whole dollars. Unchanged
      // schedules can contain published ratios, such as Form 8582 Part VI.
      if(entries!==base.lines[doc] && !Object.values(entries).every(Number.isSafeInteger))
        throw Error("Check the amounts for "+doc+".");
      const kind=doc.split("-")[0];
      if(originals[kind]) continue;
      if(!base.supplemental[kind]) throw Error("Missing form "+doc+". Get a new kit.");
      originals[kind]=base.supplemental[kind];
    }
    return {...base,lines,originals,care};
  }
  // The FTB applies a prior-year credit election first. Charges can use up
  // the remaining refund. Keep the original tax, payments and line 111 intact.
  function finalBalances(data,choice) {
    if(data.business) throw Error("Use a personal return for Form 540.");
    const lines=applyToNextYear(data,choice);
    if(choice?.charges===undefined) return lines;
    const amount=choice.charges;
    if(!Number.isSafeInteger(amount) || amount<0 || amount>99999999 || choice.chargesVerified!==true)
      throw Error("Verify the whole-dollar interest and penalties on Form 540 line 112.");
    const rule=data.payments.find(p=>p.form==="CA540"), policy=rule?.late;
    const ca=lines.CA540;
    if(policy?.method!=="resident-interest-v1" || ca[policy.line]!==undefined || ca["110"] || ca["113"] ||
       (ca["100"]||0)!==(ca[policy.before]||0) || (ca[rule.due]||0)!==(ca[policy.before]||0) ||
       (ca[policy.remaining]||0)!==(ca[policy.refund]||0) ||
       (ca[rule.over]||0)!==(ca[policy.credit]||0)+(ca[policy.remaining]||0) ||
       ca[rule.tax]-ca[rule.paid]!== (ca[policy.before]||0)-(ca[rule.over]||0))
      throw Error("Reconcile the original Form 540 before adding charges.");
    if(!amount) return lines;
    const net=(ca[policy.before]||0)+amount-(ca[policy.remaining]||0);
    if(!Number.isSafeInteger(net) || Math.abs(net)>99999999)
      throw Error("Check the final Form 540 balance.");
    const result={...ca,[policy.line]:amount};
    delete result[rule.due];
    delete result[policy.refund];
    if(net>0) result[rule.due]=net;
    else result[policy.refund]=-net;
    return {...lines,CA540:result};
  }
  return {project,settleFederal,settleCalifornia,finalBalances};
})();
