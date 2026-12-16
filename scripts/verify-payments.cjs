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
    if(sample==="ordinary25" || sample==="estimates25") {
        const refund=sample==="estimates25";
        const request={federal:refund?1000:0,california:refund?500:0,confirmed:true,
            charges:127,chargesVerified:true};
        const settle=overrides=>({...data,lines:HouseholdTax.finalBalances(data,{...request,...overrides})});
        const record=next=>reviewed(next,person);
        const get=(records,key)=>records.CA540.find(row=>row.key===key)?.value;
        const payment=rows=>rows.find(e=>e.rule.form==="CA540");
        const method={...choice,amount:refund?44:4536};
        for(const patch of [{charges:-1},{charges:"20"},{charges:127.5},{charges:1e8},{chargesVerified:false}])
            assert.throws(()=>settle(patch),/line 112/);
        const untouched=JSON.stringify(data.lines);
        const zero=settle({charges:0});
        assert.deepEqual(record(zero),docs);
        const late=settle({}), rows=record(late);
        assert.deepEqual(rows["1040"],docs["1040"]);
        assert.deepEqual(rows,prepare(data,person,{reporting,other:"Association dues"},request));
        assert.equal(get(rows,"112"),"127");
        assert.equal(get(rows,"113"),undefined);
        assert.equal(get(rows,"111"),get(docs,"111"));
        assert.equal(get(rows,"100"),get(docs,"100"));
        assert.throws(()=>balances(data,rows),/latest calculation/);
        assert.throws(()=>balances(late,docs),/latest calculation/);
        assert.throws(()=>HouseholdTax.finalBalances(late,{...request,federal:0,california:0}),/Reconcile/);
        let payable=late, filed=rows;
        if(refund) {
            assert.equal(get(rows,"98"),"500");
            assert.equal(get(rows,"99"),"1656");
            assert.equal(get(rows,"115"),"1529");
            assert.equal(get(rows,"114"),undefined);
            assert(!payment(balances(late,rows)));
            const deposit=(input,values,amount)=>TaxRefund.assemble(input,values,{},{
                confirmed:true,copyConfirmed:true,federal:[],california:[{amount,type:"checking",
                route:"010000003",repeatRoute:"010000003",number:"XL-009",repeatNumber:"XL-009"}]});
            const direct=deposit(late,rows,1529);
            assert.equal(direct.california[0].entries.find(d=>d.key==="deposit1").value,"1529");
            assert.throws(()=>deposit(late,rows,1656),/remaining refund/);
            assert.throws(()=>deposit(late,docs,1656),/latest calculation/);
            const exact=settle({charges:1656}), cleared=record(exact);
            assert.equal(get(cleared,"115"),"0");
            assert(!payment(balances(exact,cleared)));
            assert.throws(()=>deposit(exact,cleared,1),/available refund/);
            payable=settle({charges:1700});
            filed=record(payable);
            assert.equal(get(filed,"115"),undefined);
            assert.throws(()=>deposit(payable,filed,1),/available refund/);
        } else {
            assert.equal(get(rows,"111"),"4409");
            const approved={destination:"personal",compared:true,authorized:true};
            const pack=TaxPdf.prepared(late,rows,{},attachmentPages(late,person),approved);
            await save(".late-personal",pack);
            await save(".late-payment",voucher(late,rows,"CA3582",method));
        }
        assert.equal(payment(balances(payable,filed)).amount,method.amount);
        const mailing=PaperReview.details(payable,filed,TaxPdf.printSets(payable,filed,{},[]),"CA540","paper");
        assert.equal(mailing.amount,method.amount);
        assert.equal(mailing.address.at(-1),"Sacramento, CA 94267-0001");
        assert.throws(()=>voucher(payable,filed,"CA3582",{...method,amount:4409}),/balance/);
        assert.throws(()=>voucher(payable,filed,"CA3582",{...method,paperAllowed:false}),/method/);
        const changed=structuredClone(filed);
        changed.CA540.find(e=>e.key==="112").value="9";
        assert.throws(()=>balances(payable,changed),/latest calculation/);
        assert.equal(JSON.stringify(data.lines),untouched);
    }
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
