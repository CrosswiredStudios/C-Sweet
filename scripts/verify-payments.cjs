// Exercise the same finalized entries used to fill and print the originals.
async function checkPayments(data,docs,person,save) {
    const {balances,voucher}=TaxPayments;
    const sample=process.argv[3];
    const snapshot=JSON.stringify(docs);
    const choice={method:"efile",confirmed:true,paperAllowed:true,phone:"5595550123"};
    const issue=async(input,rows,kind,amount)=>{
        const valid={...choice,amount,method:kind==="1040V"||kind==="CA3522"?"check":"efile"};
        const make=opts=>voucher(input,rows,kind,{...valid,...opts});
        for(const change of [{method:"online"},{method:"paid"},{amount:amount+1},{confirmed:false}])
            assert.throws(()=>make(change));
        if(valid.method==="efile") assert.throws(()=>make({method:"check"}));
        if(kind==="CA3582") assert.throws(()=>make({paperAllowed:false}));
        if(input.business) assert.throws(()=>make({phone:"5551234"}));
        const copy=make({});
        assert.equal(copy.type,"application/pdf");
        await save("."+kind+".pdf",copy);
    };
    const current=balances(data,docs);
    if(data.business) {
        if(sample==="annual-due25") {
            assert.equal(current[0].kind,"CA3522");
            await issue(data,docs,"CA3522",800);
            return;
        }
        if(sample!=="fee-due25") {
            assert.equal(current.length,0);
            assert.throws(()=>voucher(data,docs,"CA3522",{...choice,amount:800}));
            return;
        }
        await issue(data,docs,"CA3588",700);
        const business=(fee,paid,inputs)=>{
            const ca={...data.lines.CA568,2:fee,7:800+fee,8:paid,12:paid,14:paid,16:800+fee-paid,21:800+fee-paid};
            const input={...data,lines:{...data.lines,CA568:ca},llcPayments:inputs};
            const rows=prepare(input,person,{reporting:"yes"});
            return [input,rows];
        };
        const [both,bothDocs]=business(900,0,[0,0,0,0]);
        assert.equal(balances(both,bothDocs)[0].amount,800);
        assert.throws(()=>voucher(both,bothDocs,"CA3588",{...choice,amount:1700}));
        for(const inputs of [null,[500,0,0,0],[400,0,100,0],[0,0,0,500],[800,0,0,0]]) {
            const [other,otherDocs]=business(900,500,inputs);
            assert.match(balances(other,otherDocs)[0].blocked,/allocation/);
            assert.throws(()=>voucher(other,otherDocs,"CA3588",{...choice,amount:1200}));
        }
    } else {
        for(const [kind,doc,key] of [["CA3582","CA540","114"],["1040V","1040","37"]]) {
            const amount=data.lines[doc][key];
            if(!amount) {
                assert.throws(()=>voucher(data,docs,kind,{...choice,amount:1}));
                continue;
            }
            assert.equal(current.find(e=>e.kind===kind).amount,amount);
            const change=rows=>({...docs,[doc]:rows});
            const noId=change(docs[doc].filter(e=>e.key!=="ssn"));
            assert.throws(()=>voucher(data,noId,kind,{...choice,amount,method:kind==="1040V"?"check":"efile"}),/identity/);
            const stale=change(docs[doc].map(e=>e.key===key?{...e,value:String(amount+1)}:e));
            assert.throws(()=>voucher(data,stale,kind,{...choice,amount}),/latest calculation/);
            await issue(data,docs,kind,amount);
        }
    }
    assert.equal(JSON.stringify(docs),snapshot);
}
