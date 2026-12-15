// Every qualifying-child case reaches the same private review after the agent handoff.
function checkDependents(data,person) {
    if(data.business) return;
    const run=(rows,p=person)=>reviewed({...data,childReview:rows},p);
    if(!data.kids) {
        assert.throws(()=>run([{}]),/every qualifying child/);
        return;
    }
    const snapshot=JSON.stringify(data.childReview);
    for(const bad of [undefined,[],[...data.childReview,{}]]) assert.throws(()=>run(bad),/every qualifying child/);
    assert.throws(()=>run(data.childReview,{...person,children:[]}),/Match/);
    const review=(change,p=person)=>run([{...data.childReview[0],...change},...data.childReview.slice(1)],p);
    const birth=dob=>({...person,children:[{...person.children[0],dob},...person.children.slice(1)]});
    for(const dob of ["2008-12-31","2026-01-01","2014-02-29","2015-1-11",undefined])
        assert.throws(()=>review({},birth(dob)),/age/);
    review({},birth("2009-01-01"));
    const baby=birth("2025-12-31");
    assert.throws(()=>review({residence:"born"}),/birth year/);
    assert.throws(()=>review({residence:"12"},baby),/birth year/);
    assert.throws(()=>review({residence:"born"},baby),/newborn/);
    for(const bad of ["", "6", 7, "7.5", "13", "review"]) assert.throws(()=>review({residence:bad},null));
    for(const key of ["student","disabled"]) {
        for(const bad of [undefined,false,"", "maybe"]) assert.throws(()=>review({[key]:bad},null));
    }
    const keys=docs=>docs["1040"].map(e=>e.key).filter(k=>/^(student|disabled)0$/.test(k));
    for(const student of ["yes","no"]) for(const disabled of ["yes","no"]) {
        const flags={student,disabled};
        const expected=Object.keys(flags).filter(k=>flags[k]==="yes").map(k=>k+"0");
        assert.deepEqual(keys(review(flags)),expected);
        assert.deepEqual(keys(review(flags,null)),expected);
    }
    const redacted=review({},null);
    for(const doc of ["1040","CA540","EIC"]) assert(!redacted[doc]?.some(e=>/^(name|first|ssn|last|relation|birth)/.test(e.key)));
    for(const residence of ["7","8","9","10","11","12","overHalf","born"]) {
        const result=review({residence,student:"no"},residence==="born"?baby:person);
        if(!data.lines.EIC) {assert(!result.EIC);continue;}
        const months=residence==="born"?"12":residence==="overHalf"?"7":residence;
        assert.equal(result.EIC.find(e=>e.key==="months0").value,months);
        assert.equal(result.EIC.filter(e=>e.key.startsWith("birth0")).map(e=>e.value).join(""),
            residence==="born"?"2025":"2012");
    }
    assert.equal(snapshot,JSON.stringify(data.childReview));
}
