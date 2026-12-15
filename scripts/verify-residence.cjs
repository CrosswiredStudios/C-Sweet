const validRent={paid:"yes",exempt:"no",owner:"no",spouse:"no"};

async function checkResidence(data,person,save) {
    if(data.business) return;
    const exempt=["county","same","physicalCity","physicalStreet","phone","email","suffix","priorLast"];
    const blank=reviewed(data,null);
    assert(!blank.CA540.some(row=>exempt.includes(row.key)));
    assert.throws(()=>reviewed(data,{...person,filing:undefined}),/residence/);
    const none=reviewed(data,{...person,filing:{residence:"none",county:"Stale"}});
    assert(!none.CA540.some(row=>exempt.includes(row.key)));
    const dues=reviewed(data,person);
    assert(dues.CA540.some(row=>row.key==="same"));
    if(process.argv[3]!=="wages25") return;
    const {qualify,apply}=RenterCredit;
    const run=patch=>qualify(data,{...validRent,...patch});
    for(const patch of [{paid:"no"},{exempt:"yes"},{owner:"yes",spouse:"yes"},{spouse:"yes",apart:"no"}])
        assert(!run(patch).amount);
    for(const key of ["owner","spouse"]) {
        assert.throws(()=>run({[key]:"yes"}),/questions/);
        assert.equal(run({[key]:"yes",apart:"yes"}).amount,60);
    }
    assert.throws(()=>run({paid:""}));
    const copy=(joint,agi)=>({...data,joint,lines:{...data.lines,CA540:{...data.lines.CA540,17:agi}}});
    for(const [joint,limit,credit] of [[false,53994,60],[true,107988,120]]) {
        assert.equal(qualify(copy(joint,limit-1),validRent).amount,credit);
        assert.equal(qualify(copy(joint,limit),validRent).amount,credit);
        assert(!qualify(copy(joint,limit+1),validRent).amount);
    }
    const changed=structuredClone(data.assembly);
    changed.residence.renter.joint.credit=180;
    assert.equal(qualify({...data,assembly:changed},validRent).amount,180);
    for(const [paid,due,over] of [[300,24,0],[324,0,0],[350,0,26]]) {
        const simulated=copy(true,60000);
        simulated.lines.CA540["95"]=paid;
        const adjusted=apply(simulated,validRent), lines=adjusted.lines.CA540;
        assert.deepEqual([lines["114"]||0,lines["115"]||0],[due,over]);
        assert.equal(TaxPayments.balances(adjusted,reviewed(adjusted,person)).some(e=>e.kind==="CA3582"),!!due);
    }
    const low=copy(true,50000);
    Object.assign(low.lines.CA540,{"35":30,"48":30,"64":30});
    const limited=apply(low,validRent);
    assert.equal(limited.renter.used,30);
    assert.equal(limited.lines.CA540["115"],low.lines.CA540["95"]);
    assert(!data.lines.CA540["46"] && !data.lines.CAP);
}

async function saveResidence(data,profile,save) {
    const next=RenterCredit.apply(data,validRent);
    assert.throws(()=>RenterCredit.apply(next,validRent));
    const ca=next.lines.CA540, p=next.lines.CAP;
    assert.deepEqual([ca["40"],ca["46"],ca["47"],ca["48"],ca["64"],ca["115"]],[340,120,460,156,156,1644]);
    assert.deepEqual([p.III11,p.III15a,p.III15b,p.III15c],[276,120,120,156]);
    assert.equal(data.lines.CA540["115"],1524);
    assert(!data.lines.CAP.III11);
    const details={...profile,primary:{...profile.primary,suffix:"JR",fund:true},
        spouse:{...profile.spouse,priorLast:"Prior"},
        filing:{residence:"different",county:"Fresno",contact:"both",phone:"5595550123",email:"test@example.org",
            physical:{street:"44 Test St",unit:"A",city:"Fresno",zip:"93701"}}};
    const docs=reviewed(next,details);
    assert(!docs.CA540.some(e=>e.key==="same"));
    assert(!docs["1040"].some(e=>e.key==="spouseFund"));
    assert.throws(()=>reviewed(next,{...details,filing:{...details.filing,physical:profile.address}}),/match/);
    const sets=TaxPdf.printSets(next,docs);
    await save(".residence",TaxPdf.bundle(next,docs,[]));
    const fs=require("node:fs");
    fs.writeFileSync(process.argv[2]+".residence.json",JSON.stringify(
        Object.fromEntries(Object.entries(docs).map(([key,rows])=>[key,xfdf(key,rows)]))));
    for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]])
        fs.writeFileSync(process.argv[2]+".residence."+suffix+".pdf",TaxPdf.printCopy(next,group));
}
