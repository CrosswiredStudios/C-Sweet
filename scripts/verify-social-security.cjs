// Exercise the real packet before and after the local payroll review.
async function checkSocialSecurity(base,person,save) {
  const label=process.argv[3];
  if(!["payroll-credit25","payroll-extension25","payroll-household25"].includes(label)) return;
  const household=label==="payroll-household25", extension=label==="payroll-extension25"?100:0;
  const {apply,calculate}=SocialSecurity, both=["primary","primary"], split=["primary","spouse"];
  const rows=[
    {employer:0,wages:"109000",tips:"1000",withheld:"6820"},
    {employer:1,wages:"80000",tips:"0",withheld:"4960"}
  ];
  const test=(patch,owners=both,data=base)=>calculate(data,owners,[rows[0],{...rows[1],...patch}]);
  const before=JSON.stringify(base.lines);
  const result=test({});
  assert.equal(result.credit,862);
  assert.deepEqual(result.summaries.map(r=>[r.wages,r.withheld,r.excess]),[[19000000,1178000,86180],[0,0,0]]);
  for(const employer of [null,0,2,-1,"1"]) assert.throws(()=>test({employer}));
  for(const value of ["",0,"5e3","4960.01","1.001","10918.21","-10"]) assert.throws(()=>test({withheld:value}));
  assert.throws(()=>test({tips:"-1"}));
  assert.throws(()=>test({},["spouse",""]),/recipient/);
  assert.throws(()=>test({},split,{...base,joint:false}),/recipient/);
  assert.throws(()=>calculate(base,both,rows.slice(1)));
  if(household) {
    assert.throws(()=>test({},split),/Schedule SE/);
    assert.throws(()=>test({},["spouse","spouse"]),/Schedule SE/);
    assert.equal(base.lines["SE-primary"]["12"],321);
    assert.equal(base.lines["SE-spouse"]["12"],1130);
  } else {
    assert.equal(test({},split).credit,0);
    assert.equal(test({employer:0},split).credit,0);
    assert.equal(test({},["spouse","spouse"]).credit,862);
    assert.equal(test({wages:"66100",withheld:"4098.20"}).credit,0);
    assert.equal(test({wages:"66108",withheld:"4098.69"}).credit,0);
    assert.equal(test({wages:"66108",withheld:"4098.70"}).credit,1);
    assert.equal(apply(base,test({},split)),base);
    const third={...base,jobs:[...base.jobs,[1000]]};
    const replacement={employer:1,wages:"79000",tips:"0",withheld:"4898"};
    assert.equal(calculate(third,[...both,"primary"],[rows[0],replacement,{...replacement,wages:"1000",withheld:"62"}]).credit,862);
    assert.throws(()=>calculate(third,[...both,"primary"],[rows[0],{...replacement,employer:0},replacement]));
  }
  const next=apply(base,result), f=next.lines["1040"], schedule=next.lines.S3;
  assert.deepEqual(schedule,{"11":862,"15":extension+862,...(extension?{"10":extension}:{})});
  assert.equal(f["31"],extension+862);
  assert.equal(f["25d"],24300);
  assert.equal(f["33"],25162+extension);
  assert.equal(f["37"],household?6469:undefined);
  assert.equal(f["35a"],household?undefined:464+extension);
  assert.equal(next.lines.CA540,base.lines.CA540);
  assert.throws(()=>apply(next,result),/only once/);
  assert.deepEqual(apply(base,result).lines,next.lines);
  const timing=Installments.evaluate(next,"federal");
  assert.equal(timing.withheld,25162);
  assert.equal(timing.extension,extension*100);
  assert.equal(timing.tax,household?31631:24698);
  const blank=reviewed(next,null);
  assert(!JSON.stringify(blank).includes("123456789"));
  const docs=reviewed(next,person), sets=TaxPdf.printSets(next,docs);
  assert(sets.copy);
  for(const pages of [sets.federal,sets.california])
    assert.equal(pages.filter(page=>page.doc==="S3").length,1);
  if(!household) {
    const allocation=applyToNextYear(next,{federal:100,california:0,confirmed:true});
    assert.equal(allocation["1040"]["35a"],364+extension);
    assert.equal(allocation["1040"]["36"],100);
  }
  assert.equal(JSON.stringify(base.lines),before);
  await save(".social",TaxPdf.bundle(next,docs,[]));
  const fs=require("node:fs");
  fs.writeFileSync(process.argv[2]+".social.json",JSON.stringify(
    Object.fromEntries(Object.entries(docs).map(([key,rows])=>[key,xfdf(key,rows)]))));
  for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]])
    fs.writeFileSync(process.argv[2]+".social."+suffix+".pdf",TaxPdf.printCopy(next,group));
}
