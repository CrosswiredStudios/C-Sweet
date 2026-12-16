// Exercise the private step against the actual client packet. All stock
// option amounts and business figures below are synthetic test inputs.
async function checkMinimumTax(base,person,save,linkedActivities) {
  if(base.business) {
    assert.equal(base.supplemental,null);
    assert.throws(()=>MinimumTax.calculate(base,[]));
    return;
  }
  const sample=process.argv[3], original=structuredClone(base.lines);
  const none={kind:"none"};
  const options=amount=>[{price:"10.00",value:""+(10+amount),shares:"1"}];
  const project=(amount,trade=none)=>MinimumTax.calculate(base,options(amount),trade);
  const regular=MinimumTax.calculate(base,[],none);
  assert.deepEqual(regular.data.lines,base.lines);
  assert.deepEqual(Object.keys(regular.data.originals),Object.keys(base.originals));
  assert(!base.supplemental.S2===!!base.lines.S2);
  const scenarios={
    single25:700000, family25:90000, bank25:100000, improvements25:150000, "annual-household25":120000
  };
  if(base.lines.E) {
    assert.throws(()=>MinimumTax.calculate(base,[]),/business income/);
    assert.throws(()=>project(0,{kind:"owned",receipts:"999999.99",income:""}));
    assert.throws(()=>project(0,{kind:"owned",receipts:"100",income:"110"}));
    assert.equal(project(0,{kind:"owned",receipts:"1000000",income:"5000"}).ca["17"],0);
    assert.equal(project(0,{kind:"owned",receipts:"999999.99",income:"5000"}).ca["17"],5000);
  }
  if(["basis25","prior25","loss25"].includes(sample)) {
    const adjusted=project(300000).data.lines;
    for(const key of ["8582","CA3801"]) {
      assert(Object.values(original[key]).some(x=>!Number.isInteger(x)));
      assert.deepEqual(adjusted[key],original[key]);
    }
    assert(adjusted["6251"]["11"]>0);
  }
  if(sample==="ca-only25") {
    assert.equal(regular.us["2a"],31500);
    assert.equal(regular.ca["3"],6400);
    assert.equal(regular.ca["21"],51000);
  }
  if(sample==="both-itemized25") {
    assert.equal(regular.us["2a"],40000);
    assert.equal(regular.ca["2"],1500);
    assert.equal(regular.ca["3"],23000);
    assert.equal(regular.ca["21"],52000);
  }
  if(sample==="ocr-itemized25") {
    assert.equal(regular.us["4"],87600);
    assert.equal(regular.ca["2"],900);
    assert.equal(regular.ca["21"],92500);
  }
  if(sample==="workpay25") assert.equal(regular.us["4"],52000);
  if(!Object.hasOwn(scenarios,sample)) return;
  const trade=linkedActivities??(sample==="improvements25"?{kind:"owned",receipts:"75000",income:"10000"}:none);
  const {data,ca,us}=project(scenarios[sample],trade);
  const f=data.lines["1040"], c=data.lines.CA540, s=data.lines.S2;
  assert.throws(()=>MinimumTax.calculate(data,[],trade),/original/);
  assert.deepEqual([f["17"],s["2"],s["3"]],[us["11"],us["11"],us["11"]]);
  assert.equal(c["61"],ca["26"]);
  if(sample==="annual-household25") {
    assert.equal(trade.kind,"activities");
    assert.deepEqual([ca["17"],ca["21"],ca["26"],c["64"],c["114"]],[52911,240000,246,6887,5087]);
    assert.equal(us["11"],19385);
  }
  if(sample==="single25") {
    assert.deepEqual([us["4"],us["5"],us["7"],us["11"]],[775001,50937,197956,190001]);
    assert.deepEqual([ca["22"],ca["24"],ca["26"]],[0,54250,51322]);
    assert.equal(project(626350-75001).us["5"],88100);
    assert.equal(project(626352-75001).us["5"],88099);
    assert.equal(project(347810-75001).ca["22"],92748);
    for(const [net,tax] of [[239100,62166],[239102,62167]])
      assert.equal(project(net+88100-75001).us["7"],tax);
    for(const patch of [{shares:"-1"},{shares:"2.0"},{price:"1e3"},{value:""},{value:"0"},{value:"1.000"},
                        {value:"99999999",shares:"99999999"}])
      assert.throws(()=>MinimumTax.calculate(base,[{...options(20)[0],...patch}]));
    const lot={price:"10.00",value:"10.25",shares:"1"};
    assert.equal(MinimumTax.calculate(base,[lot,lot]).iso,1);
    const later=structuredClone(base);
    later.assembly.minimumTax.federal.single.exemption+=100;
    assert.equal(MinimumTax.calculate(later,options(700000)).us["5"],51037);
    delete later.supplemental.CAP;
    assert.throws(()=>MinimumTax.calculate(later,options(700000)),/Missing/);
  }
  if(sample==="family25") {
    assert.deepEqual([us["11"],ca["26"],f["19"],f["28"],f["35a"],c["115"]],[434,1093,3380,1020,7948,707]);
    const child=data.lines["8812"];
    assert.deepEqual([child["13"],child["14"],child["16a"],child["17"],child["27"]],[3380,3380,1020,1020,1020]);
    assert.equal(project(463747-60000).ca["22"],123666);
    assert.equal(project(1252702-60000).us["5"],136999);
  }
  if(sample==="bank25") {
    const marginal=project(66000).data.lines;
    assert(!marginal["6251"] && !marginal.S2 && marginal.CAP);
    assert.equal(marginal.CA540["61"],0);
    assert(!project(61667).data.lines.CAP);
    assert.deepEqual([us["11"],ca["26"],f["18"],f["19"],f["28"],f["33"],f["35a"]],[3314,1893,6500,4400,0,6707,4607]);
    assert.deepEqual([c["64"],c["114"]],[1893,93]);
    assert(!("115" in c) && !("97" in c) && !("99" in c));
    assert(!("16a" in data.lines["8812"]));
    assert.throws(()=>applyToNextYear(data,{confirmed:true,federal:4608,california:0}));
    const applied=applyToNextYear(data,{confirmed:true,federal:2000,california:0});
    assert.equal(applied["1040"]["35a"],2607);
    assert.throws(()=>applyToNextYear(data,{confirmed:true,federal:0,california:1}));
  }
  if(sample==="improvements25") {
    assert.deepEqual([s["4"],s["21"],us["11"],f["24"],f["37"]],[2825,2825,26875,43358,26858]);
    assert.deepEqual([ca["17"],ca["26"],c["64"],c["114"]],[10000,5566,11335,9535]);
    assert(!("34" in f) && !("35a" in f));
  }
  assert.deepEqual(original,base.lines);
  const docs=reviewed(data,person);
  for(const doc of ["6251","CAP","S2"]) assert(docs[doc].some(row=>row.key==="ssn" && row.value==="123-45-6789"));
  const blank=reviewed(data,null);
  assert(!blank["6251"].some(row=>row.key==="ssn"));
  assert(!blank.CAP.some(row=>row.key==="names"));
  const sets=TaxPdf.printSets(data,docs);
  assert(sets.copy);
  assert.equal(sets.federal.filter(r=>r.doc==="S2").length,1);
  assert.equal(sets.california.find(r=>r.doc==="CAP").pages.length,4);
  await save(".amt",TaxPdf.bundle(data,docs,[]));
  const fs=require("node:fs");
  fs.writeFileSync(process.argv[2]+".amt.json",JSON.stringify(
    Object.fromEntries(Object.entries(docs).map(([key,rows])=>[key,xfdf(key,rows)]))));
  for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]])
    fs.writeFileSync(process.argv[2]+".amt."+suffix+".pdf",TaxPdf.printCopy(data,group));
}
