// Run inside the checked offline source in verify-official-kit.py.
// The routing numbers below are synthetic examples with valid checksums.
async function checkRefund(data,docs,save) {
    const attempt=(request,forms=docs)=>TaxRefund.assemble(data,forms,{},request);
    const exportForms=request=>TaxRefund.originals(data,docs,{},request);
    const empty={confirmed:true,copyConfirmed:true,federal:[],california:[]};
    assert.throws(()=>attempt(empty));
    if(data.business) {
        assert.equal(data.splitOriginal,null);
        return;
    }
    const field=(doc,key)=>doc.find(x=>x.key===key)?.value;
    const us=docs["1040"], ca=docs.CA540;
    const fed=Number(field(us,"35a")||0), state=Number(field(ca,"115")||0);
    assert.equal(Boolean(data.splitOriginal),Boolean(data.kids)||data.jobs.length>1||(data.lines["1040"]["35a"]||0)>=2);
    const row=(amount,number="00Z-109",type="checking",route="010000003")=>
        ({amount,number,repeatNumber:number,type,route,repeatRoute:route});
    const original=JSON.stringify(docs);
    const single={...empty,federal:fed?[row(fed)]:[],california:state?[row(state,"00CA-908","savings","320000007")]:[]};
    if(!fed) assert.throws(()=>attempt({...single,federal:[row(1)]}));
    if(!state) assert.throws(()=>attempt({...single,california:[row(1)]}));
    if(!fed && !state) return;
    const direct=attempt(single);
    assert(!direct.federal.some(d=>d.doc==="8888"));
    const first=direct.federal[0].entries;
    assert.equal(field(first,"route1"),fed?"010000003":undefined);
    assert.equal(field(first,"account1"),fed?"00Z-109":undefined);
    const ftb=direct.california[0].entries;
    assert.equal(field(ftb,"deposit1"),state?String(state):undefined);
    assert.equal(field(ftb,"account1"),state?"00CA-908":undefined);
    if(!["wages25","bank25","estimates25","ocr-workpay25","improvements25"].includes(process.argv[3])) return;
    await save(".one",TaxPdf.privateBundle(data,direct));
    assert.throws(()=>exportForms(single),/editable agency/);
    assert.throws(()=>exportForms({...single,editable:true,confirmed:false}),/Confirm/);
    const allow={compared:true,authorized:true};
    assert.throws(()=>TaxPdf.prepared(data,docs,{},[],{...allow,destination:"private-refund"}),/bank entries/);
    assert.throws(()=>TaxPdf.prepared(data,{...docs,"1040":first,CA540:ftb},{},[],
      {...allow,destination:"personal"}),/separate private/);
    await save(".one-filled",exportForms({...single,editable:true}));
    const change=patch=>attempt({...single,federal:[{...row(fed),...patch}]});
    for(const bad of [{amount:0},{amount:fed-1},{amount:fed+1},{amount:1.5},{amount:"1"},{type:"other"},
        {repeatNumber:"wrong"},{repeatRoute:"000000000"},{number:""},{number:"(redacted)"}])
        assert.throws(()=>change(bad));
    for(const route of ["000000000","010000004","321","999999999","330000000","010000003 "])
        assert.throws(()=>change({route,repeatRoute:route}),/ACH/);
    for(const number of ["--","12 122","123456789012345678","123<12","a\n",""])
        assert.throws(()=>change({number,repeatNumber:number}),/account letters/);
    assert.throws(()=>attempt({...single,confirmed:false}));
    assert.throws(()=>attempt(single,{...docs,"1040":us.filter(r=>r.key!=="ssn")}),/identity/);
    assert.throws(()=>attempt(single,{...docs,"1040":us.map(r=>r.key==="35a"?{...r,value:"1"}:r)}),/refund/);
    assert.throws(()=>attempt({...single,federal:[row(1),row(fed-1,"00z109")]}),/different accounts/);
    assert.throws(()=>attempt({...single,federal:Array(4).fill(row(1))}));
    assert.throws(()=>attempt({...single,california:Array(3).fill(row(1))}));
    const split={...empty,federal:[row(1),row(2,"00AZ-423809001234","savings","320000007"),row(fed-3,"000001234")],
        california:state?[row(1,"C-000123","savings"),row(state-1,"00Z-123456789ABCD","checking","320000007")]:[]};
    assert.throws(()=>attempt({...split,copyConfirmed:false}),/California/);
    if(state) assert.throws(()=>attempt({...split,california:[row(1,"C-01"),row(state,"C-02")]}),/remaining refund/);
    const two=attempt({...split,federal:[row(1),row(fed-1,"91")]});
    assert(!field(two.federal.find(f=>f.doc==="8888").entries,"account3"));
    const sets=attempt(split);
    assert(sets.copy);
    assert.deepEqual(sets.california.slice(sets.stateCount),sets.federal);
    assert.equal(field(sets.federal[0].entries,"split"),"1");
    assert(!field(sets.federal[0].entries,"route1"));
    const form=sets.federal.find(f=>f.doc==="8888");
    assert.deepEqual(form.pages,[1]);
    assert.equal(field(form.entries,"year"),"25");
    assert.equal(field(form.entries,"total"),String(fed));
    assert.equal(JSON.stringify(docs),original);
    assert(!JSON.stringify(data).includes("00AZ-423809001234"));
    await save(".split",TaxPdf.privateBundle(data,sets));
    assert.throws(()=>exportForms({...split,editable:true,copyConfirmed:false}),/California/);
    await save(".split-filled",exportForms({...split,editable:true}));
    assert.equal(JSON.stringify(docs),original);
}
