// Take the year-end interests and receipts from the actual LLC packet.
// Inspect both the full return and the member-only copies.
async function checkMemberReceipts(base,person,save) {
  const sample=process.argv[3];
  if(!["books25","north25","negative-llc25"].includes(sample)) return;
  const {amounts,project,page}=MemberReceipts;
  const direct={mode:"direct",verified:true};
  const manual=(values,source=base)=>project(source,{mode:"entered",verified:true,values});
  assert.equal(project(base,{mode:"separate"}),base);
  assert.throws(()=>project(base,{mode:"direct"}),/Confirm/);
  assert.throws(()=>manual(["30000"]));
  const bad=structuredClone(base.lines);
  bad.CA568.B1b++;
  assert.throws(()=>project({...base,lines:bad},direct),/receipts/);
  if(sample==="north25") {
    assert.equal(amounts(base).automatic,false);
    assert.throws(()=>project(base,direct));
    for(const row of [["15000","14999.99"],["15000","15000.01"],["","30000"],["1e4","20000"],["-1","30001"],["1.001","29999"]])
      assert.throws(()=>manual(row));
    const split=manual(["17777.33","12222.67"]);
    assert.deepEqual(split.memberReceipts,[1777733,1222267]);
    assert.equal(page(split,null,1).rows[0][1],1222267);
    return;
  }
  const next=project(base,direct);
  assert.equal(base.memberReceipts,undefined);
  assert.deepEqual(next.memberReceipts,[1800000,1200000]);
  assert.throws(()=>manual(["12000","18000"]),/direct interest/);
  if(sample==="negative-llc25") {
    assert.equal(amounts(base).basis,"loss");
    assert.equal(base.lines["K1-01"].J1,50);
    assert.equal(base.lines["K1-01"].J3,60);
    return;
  }
  assert.equal(amounts(base).basis,"profit");
  const centsCase=structuredClone(base.lines);
  centsCase.CA568.B1b=centsCase["1065"]["1b"]=1;
  centsCase.CA568.B1c=centsCase["1065"]["1c"]=29999;
  for(const i of [0,1]) for(const j of [0,1])
    centsCase[memberCopy("K1",i)]["J"+j]=i?39.99:60.01;
  const rounded={...base,lines:centsCase};
  assert.throws(()=>project(rounded,direct));
  assert.deepEqual(manual(["18002.40","11996.60"],rounded).memberReceipts,[1800240,1199660]);
  assert.throws(()=>manual(["18002.41","11996.59"],rounded));
  const pages=attachmentPages(next,person), docs=prepare(next,person,{reporting:"yes"});
  const sets=TaxPdf.printSets(next,docs,{},pages);
  assert.deepEqual(sets.california.map(item=>item.doc),
    ["CA568","CAK1-01","CAReceipts-01","CAK1-02","CAReceipts-02","CA568-B21"]);
  assert(!sets.federal.some(item=>item.doc.startsWith("CA")));
  const statement=pages.find(p=>p.id==="CAReceipts-01");
  const attempt=(files,attachments)=>{
    assert.throws(()=>TaxPdf.printSets(next,files,{},attachments));
    assert.throws(()=>TaxPdf.bundle(next,files,attachments));
  };
  attempt(docs,pages.slice(0,-1));
  attempt(docs,[...pages,statement]);
  for(const patch of [{memberId:"234567890"},{memberIndex:1},{rows:pages.at(-1).rows},{details:pages.at(-1).details}])
    attempt(docs,pages.map(p=>p===statement?{...p,...patch}:p));
  for(const key of next.assembly.memberReceipts.columns) {
    const entries=docs["CAK1-01"];
    attempt({...docs,"CAK1-01":entries.filter(e=>e.key!==key)},pages);
    const wrong=entries.map(e=>e.key===key?{...e,value:"0"}:e);
    assert.throws(()=>memberBundle(next,{...docs,"CAK1-01":wrong},person,0));
    assert.throws(()=>TaxPdf.fill(next,"CAK1-01",wrong),/marker/);
  }
  const blank=attachmentPages(next,null);
  TaxPdf.printSets(next,prepare(next,null,{reporting:"yes"}),{},blank);
  assert(!JSON.stringify(blank).includes(person.members[0].ssn));
  const fs=require("node:fs");
  await save(".receipts",TaxPdf.bundle(next,docs,pages));
  for(const i of [0,1]) await save(".receipts.member-"+i,memberBundle(next,docs,person,i));
  fs.writeFileSync(process.argv[2]+".receipts.json",JSON.stringify(
    Object.fromEntries(Object.entries(docs).map(([key,rows])=>[key,xfdf(key,rows)]))));
  for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]])
    fs.writeFileSync(process.argv[2]+".receipts."+suffix+".pdf",TaxPdf.printCopy(next,group));

  // Use one member's share from each of two businesses for a joint return.
  const household=JSON.parse(fs.readFileSync(process.argv[2]+".household","utf8"));
  const south=JSON.parse(fs.readFileSync(process.argv[2]+".south","utf8"));
  // South lists the spouse first and has no terms, so use the verified 40% share.
  const spouse=page(manual(["12000","18000"],south),null,0);
  assert.deepEqual(household.owners,["north:primary","south:spouse"]);
  const rental=household.lines.E;
  assert.deepEqual(household.properties,["birch","loft"]);
  assert.equal(rental.PAh,base.lines["K1-01"]["1"]);
  assert.equal(rental.PBh,south.lines["K1-01"]["1"]);
  // For this scenario the user separately confirmed both rentals qualify.
  const receipts=other=>MinimumTax.combinedReceipts([
    (statement.rows[0][1]/100).toFixed(2),(spouse.rows[0][1]/100).toFixed(2),
    String(rental.A3),String(rental.B3),other
  ]);
  assert.equal(receipts("0"),"78000.00");
  const stock=[{price:"10",value:"300010",shares:"1"}];
  const projectHousehold=other=>MinimumTax.calculate(household,stock,
    {kind:"owned",receipts:receipts(other),income:"48000"});
  const below=projectHousehold("921999.99"), at=projectHousehold("922000"), above=projectHousehold("922000.01");
  assert.equal(below.ca["17"],48000);
  assert.equal(at.ca["17"],0);
  assert.deepEqual(at.ca,above.ca);
  assert.deepEqual(below.us,at.us);
  assert.deepEqual(below.data.lines.E,rental);
  assert(below.data.lines.CA540["61"]<at.data.lines.CA540["61"]);
  for(const {data,ca} of [below,at]) {
    assert.equal(data.lines.CAP["17"],ca["17"]);
    assert.equal(data.lines.CA540["61"],ca["26"]);
  }
  assert.throws(()=>receipts(""));
  assert.throws(()=>receipts("1000.001"));
}
