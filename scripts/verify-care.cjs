// Use the actual two-photo handoff and confirmed SE records. These private
// decisions are synthetic and never become part of the agent case.
async function checkCare(base,person,save) {
  const sample=process.argv[3];
  if(!base.kids || base.business) {
    assert(!base.supplemental?.["2441"]);
    return;
  }
  if(!["care25","care-low25","improvements25","ocr-improvements25","bank-cents25"].includes(sample)) return;
  const original=structuredClone(base.lines), high=sample==="care25", low=sample==="care-low25";
  const trade=base.lines.E?{kind:"owned",receipts:"65000",income:"20000"}:undefined;
  const amt=MinimumTax.calculate(base,[],trade);
  const input={owners:base.jobs.map((_,i)=>i?"spouse":"primary"),
    children:[{paid:"7000",covered:high?"1000":"0"},{paid:"2000",covered:"0"}],
    providers:["5500","3500"],benefit:high?"1000":"0",plan:high?"5000":"",funds:[]};
  function apply(patch={},projection=amt) {
    const choice=DependentCare.calculate(base,projection,{...input,...patch});
    return HouseholdTax.project(base,projection.us,projection.ca,choice);
  }
  const data=apply(), lines=data.lines, us=lines["1040"], ca=lines.CA540, care=lines["2441"];
  assert.deepEqual([us["20"],lines.S3["2"],lines.S3["8"]],[care["11"],care["11"],care["11"]]);
  assert.deepEqual(base.lines,original);
  assert.throws(()=>HouseholdTax.project(data,amt.us,amt.ca,data.care));
  if(sample==="bank-cents25") {
    assert.deepEqual([care["4"],care["5"],care["7"]],[80000,51499,133501]);
    assert(!lines.CA3506);
    return;
  }
  if(base.lines.E) {
    assert.deepEqual([care["4"],care["5"],care["11"]],[base.jobs[0][0]+11152,7435,1200]);
    assert(!lines.CA3506 && !lines.CAP);
    assert.equal(us["23"],2825);
    assert.equal(us["35a"],(base.lines["1040"]["35a"]||0)-(base.lines["1040"]["37"]||0)+1200);
    assert.equal(lines.S2["21"],2825);
    assert(data.splitOriginal && !us["37"]);
  } else {
    assert.throws(()=>apply({owners:["primary","primary"]}),/earned/);
    assert.throws(()=>apply({owners:["","spouse"]}),/recipient/);
    assert.throws(()=>apply({providers:["8999"]}),/Provider/);
    assert.throws(()=>apply({providers:["5000","2000","2000"]}));
    assert.throws(()=>apply({children:[null,null]}));
    assert.throws(()=>apply({children:[{paid:"7000",covered:"7001"},null]}));
    assert.throws(()=>apply({benefit:"5001",plan:"5000"}),/taxable/);
    assert.throws(()=>apply({benefit:"3000",plan:"2900"}),/taxable/);
    assert.throws(()=>apply({benefit:"2500",plan:"5000"}),/covered/);
    assert.throws(()=>apply({benefit:"-1"}));
    const earned=apply({owners:["spouse","primary"]}).lines["2441"];
    assert.equal(earned["4"],base.jobs[1][0]);
    const one=apply({children:[null,{paid:"9000",covered:"0"}],benefit:"0"}).lines;
    assert.equal(one["2441"]["11"],600);
    const partial=apply({children:[{paid:"9000",covered:"0"},{paid:"0",covered:"0"}],benefit:"0"}).lines;
    assert.equal(partial["2441"]["11"],1200);
    const excluded=apply({children:[{paid:"9000",covered:"5000"},null],benefit:"5000",plan:"5000"}).lines;
    assert(excluded["2441"] && !excluded.S3 && !excluded.CA3506);
    assert.equal(excluded["2441"]["29"],0);
    assert.equal(excluded["1040"]["35a"],original["1040"]["35a"]);
  }
  if(high) {
    assert.deepEqual([care["12"],care["25"],care["26"],care["29"],care["30"],care["31"]],[1000,1000,0,5000,8000,5000]);
    assert.deepEqual([care["8"],care["11"],us["19"],us["21"],us["35a"]],[20,1000,4400,5400,4854]);
    const caForm=lines.CA3506;
    assert.deepEqual([caForm["9"],caForm["12"],caForm["26"],caForm["32"],caForm["33"]],[34,340,1000,5000,5000]);
    assert.deepEqual([lines.CAP.III3,lines.CAP.III5a,lines.CAP.III5b,lines.CAP.III5c],[616,340,340,276]);
    assert.deepEqual([ca["40"],ca["47"],ca["48"],ca["64"],ca["115"]],[340,340,276,276,1524]);
    const iso=value=>MinimumTax.calculate(base,[{price:"10",value,shares:"1000"}]);
    const limited=apply({},iso("49")).lines;
    assert.deepEqual([limited.CAP.III2,limited.CAP.III5a,limited.CAP.III5b,limited.CA540["115"]],[373,340,243,1427]);
    const blocked=apply({},iso("100")).lines;
    assert(blocked["6251"] && blocked.CAP && !blocked.CA3506 && !blocked.CA540["40"]);
    const funds=apply({funds:[{source:"Child support",paid:"800"}]});
    assert.equal(funds.lines.CA3506.funds0,800);
    assert.throws(()=>apply({funds:[{source:"Test 943010000",paid:"800"}]}));
    // Keep the extension payment on Schedule 3 when Part I is added.
    // A smaller credit limit can open Schedule 8812 Part II for the first time.
    const opened=structuredClone(base);
    opened.lines.S3={"10":250,"15":250};
    Object.assign(opened.lines["1040"],{"16":4700,"18":4700,"31":250,"32":250,"33":6250});
    const paid=DependentCare.calculate(opened,amt,input);
    const amended=HouseholdTax.project(opened,amt.us,amt.ca,paid).lines;
    assert.equal(original["8812"]["16a"],undefined);
    assert.deepEqual([amended["8812"]["16a"],amended["8812"]["19"],amended["8812"]["27"]],[700,87500,700]);
    assert.deepEqual([amended.S3["2"],amended.S3["15"],amended["1040"]["35a"]],[1000,250,6950]);
    const single={...base,joint:false};
    const sole=DependentCare.calculate(single,amt,{...input,owners:["primary","primary"]});
    assert.deepEqual([sole.us["4"],sole.us["5"]],[90000,90000]);
    const simulated=structuredClone(base);
    simulated.assembly.dependentCare.benefitLimit=900;
    assert.throws(()=>DependentCare.calculate(simulated,amt,input),/taxable/);
    for(const [agi,percent,state] of [[40000,22,50],[40001,22,43],[41000,22,43],[41001,21,43],
        [43001,20,43],[70001,20,34],[100000,20,34],[100001,20,0]]) {
      const copy=structuredClone(base);
      copy.lines["1040"]["11a"]=agi;
      const x=DependentCare.calculate(copy,amt,input);
      assert.deepEqual([x.us["8"],x.multiplier],[percent,state]);
    }
  }
  if(low) {
    assert.deepEqual([us["19"],us["20"],us["21"],us["28"],us["35a"]],[1746,1200,2946,2654,9582]);
    assert.equal(lines["8812"]["13"],1746);
    assert(!lines.CA3506 && !lines.CAP);
    const both=apply({},MinimumTax.calculate(base,[{price:"2",value:"97",shares:"1000"}])).lines;
    assert.deepEqual([both["1040"]["17"],both["8812"]["13"],both["8812"]["27"]],[1734,3480,920]);
  }
  const profile={...person,children:person.children.map((child,i)=>({...child,dob:"201"+(5+i)+"-03-04"})),providers:["123456781","234567892"].map((ein,i)=>({
    ein,name:"Example Center "+(i+1),street:(i+1)+" Cedar St",city:"Fresno",zip:"93701",phone:"5595550123"}))};
  if(high) await saveResidence(data,profile,save);
  const docs=reviewed(data,profile);
  assert.equal(docs["2441"].find(item=>item.key==="address0").value,"1 Cedar St\nFresno, CA 93701");
  assert.throws(()=>reviewed(data,{...profile,providers:[profile.providers[0],profile.providers[0]]}));
  assert.throws(()=>reviewed(data,{...profile,children:[{...person.children[0],dob:"2011-01-01"},person.children[1]]}),/age/);
  const blank=reviewed(data,null);
  assert(!blank["2441"].some(row=>row.key==="providerEin0"));
  const sets=TaxPdf.printSets(data,docs);
  assert(sets.copy && sets.federal.some(f=>f.doc==="2441"));
  await save(".care",TaxPdf.bundle(data,docs,[]));
  const fs=require("node:fs");
  fs.writeFileSync(process.argv[2]+".care.json",JSON.stringify(
    Object.fromEntries(Object.entries(docs).map(([key,rows])=>[key,xfdf(key,rows)]))));
  for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]])
    fs.writeFileSync(process.argv[2]+".care."+suffix+".pdf",TaxPdf.printCopy(data,group));
}
