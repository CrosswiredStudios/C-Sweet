function checkInstallments(base) {
    if(base.business) return;
    const evaluate=Installments.evaluate;
    const us="federal",ca="california", label=process.argv[3];
    const actual=evaluate(base,us), state=evaluate(base,ca);
    if(label==="installments25") {
        assert.deepEqual([actual.paid,actual.extension,actual.current,actual.reason],[1000000,100000,913140,"timing"]);
        assert.deepEqual([state.paid,state.credit,state.extension,state.current,state.reason],[220000,10000,30000,295110,"timing"]);
        const fed=evaluate(base,us,{agi:120000,tax:10000},[0,0,0,10000,0]);
        const local=evaluate(base,ca,{agi:120000,tax:4000,withheld:1000},[0,0,0,2200,0]);
        assert.deepEqual(fed.rows.map(r=>r.gap),[203285,406570,609855,0]);
        assert.deepEqual(local.rows.map(r=>r.gap),[24533,70577,70577,0]);
        assert.equal(local.reason,"possible");
        assert.equal(fed.reason,"possible");
    }
    if(label==="estimates25") {
        assert.equal(actual.paid,50050);
        assert.deepEqual([state.paid,state.credit,state.extension],[30025,20000,29925]);
    }
    if(label==="household25") {
        assert.equal(actual.reason,"threshold");
        assert.deepEqual(state.rows.map(r=>r.gap),[112968,263592,263592,376560]);
    }
    if(label==="ocr-estimates25") {
        assert.equal(actual.tax,2146);
        assert.equal(actual.extension,25000);
        assert.deepEqual([state.paid,state.credit,state.extension],[45000,10000,2500]);
    }
    if(label!=="wages25") return;
    function sample(tax=10000,withheld=1000,paid=0,credit=0,agi=155000,extension=0) {
        return {...base,prepayments:{Federal:paid,Estimates:paid,Applied:credit,Extension:extension,FederalExtension:extension},
          lines:{"1040":{"11a":agi,"22":tax,"24":tax,"25d":withheld,"26":Math.round(paid),
            "31":Math.round(extension),"32":Math.round(extension)},
            CA540:{"17":agi,"48":tax,"64":tax,"71":withheld,"72":Math.round(paid+credit+extension)}}};
    }
    const prior={agi:150000,tax:8000,withheld:0}, example=sample();
    for(const [region,limit,shares] of [[us,1000,[0.25,0.5,0.75,1]],[ca,500,[0.3,0.7,0.7,1]]]) {
        const test=(data=example,overrides={})=>evaluate(data,region,{...prior,...overrides});
        assert.equal(test(sample(2000,2001-limit)).reason,"threshold");
        assert.equal(test(sample(2000,2000-limit)).reason,"possible");
        assert.equal(test().required,800000);
        assert.equal(test(example,{agi:150001}).required,880000);
        assert.equal(test(example,{agi:150001,tax:9000}).required,900000);
        assert.equal(test(example,{tax:0}).reason,"prior");
        assert.equal(test(sample(10000,8000)).reason,"withholding");
        assert.equal(test(sample(10000,7999)).reason,"possible");
        assert.equal(test(sample(10000,1000,0,0,155000,10000)).reason,"possible");
        assert.deepEqual(test().rows.map(row=>row.gap),shares.map(x=>Math.round(x*700000)));
        assert.equal(test(sample(10000,1000,7000)).reason,"timing");
        const payments=sample(10000,1000,7000);
        const timely=region===us?[1750,1750,1750,1750,0]:[2100,2800,0,2100,0];
        assert.equal(evaluate(payments,region,prior,timely).reason,"timely");
        assert.equal(evaluate(payments,region,prior,[7000,0,0,0,0]).reason,"timely");
        const delayed=evaluate(payments,region,prior,[0,0,0,7000,0]);
        assert.equal(delayed.reason,"possible");
        assert.equal(delayed.rows.at(-1).gap,0);
        assert.equal(evaluate(payments,region,prior,[6999.99,0,0,0,0.01]).rows.at(-1).gap,1);
        for(const bad of [[0,0],[0,0,0,6999.99,0],[7001,-1,0,0,0],[6999.999,0,0,0,0.001]])
            assert.throws(()=>evaluate(payments,region,prior,bad));
        for(const bad of [{tax:-1},{tax:0.5},{agi:NaN}]) assert.throws(()=>test(example,bad));
    }
    assert.equal(evaluate(example,ca,{...prior,withheld:7501}).reason,"prior");
    assert.equal(evaluate(example,ca,{...prior,withheld:7500}).reason,"possible");
    assert.equal(evaluate(sample(10000,1000,0,0,999999),ca,prior).required,800000);
    assert.equal(evaluate(sample(10000,1000,0,0,1000000),ca,prior).required,900000);
    assert.equal(evaluate(sample(10000,1000,0,7000),ca,prior).reason,"timely");
    const federal=sample();
    Object.assign(federal.lines["1040"],{"23":300,"24":10300,"27a":500,"28":200,"32":700});
    assert.equal(evaluate(federal,us).tax,9600);
    federal.lines["1040"]["24"]++;
    assert.throws(()=>evaluate(federal,us),/Reconcile/);
    const change=structuredClone(example);
    change.assembly.installments.california.shares=[40,30,10,20];
    change.assembly.installments.california.minimum=9001;
    assert.equal(evaluate(change,ca).reason,"threshold");
    change.assembly.installments.california.minimum=9000;
    assert.deepEqual(evaluate(change,ca).rows.map(row=>row.gap),[320000,560000,640000,800000]);
    assert.equal(evaluate(example,ca).rows[0].gap,240000);
}
