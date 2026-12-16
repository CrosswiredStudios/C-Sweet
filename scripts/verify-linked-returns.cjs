// Three independent, synthetic agent exports. Use consistent private identities
// across all six returns and compare the printed values to the editable PDFs.
async function checkLinkedReturns(home,docs,person,save) {
  const sample=process.argv[3];
  const allocated=["allocate25","rental-allocate25"].includes(sample);
  const corrected=sample==="ordinary-corrected25";
  const ordinary=sample==="ordinary25" || corrected;
  if(!ordinary && !allocated && !["annual-household25","rental-qbi25"].includes(sample)) return;
  const fs=require("node:fs");
  assert.deepEqual(home.owners,["north:primary",allocated?"south:primary":"south:spouse"]);
  assert.equal(home.linkedQbi,true);
  const duplicate=structuredClone(person);
  duplicate.shares[1].ein=duplicate.shares[0].ein;
  assert.throws(()=>schedule(home,duplicate,()=>{},"",""),/distinct partnership/);
  // Schedule E must catch duplicates even outside the linked 8995 flow.
  const manualHome={...home,linkedQbi:false,qualified:0,rentalQbi:[],memberGross:[]};
  duplicate.activities=[];
  assert.throws(()=>schedule(manualHome,duplicate,()=>{},"",""),/distinct partnership/);
  const sameCompany={...manualHome,owners:["north:primary","north:spouse"]};
  assert.throws(()=>schedule(sameCompany,duplicate,()=>{},"",""),/both recipients/);
  duplicate.shares[1].name=duplicate.shares[0].name;
  schedule(sameCompany,duplicate,()=>{},"","");
  if(allocated) {
    assert.deepEqual(home.memberGross,[18000,21000]);
    assert.equal(docs["SE-spouse"],undefined);
  }
  assert.deepEqual(home.properties,["birch","loft"]);
  assert.equal(home.kids,2);
  const field=(set,doc,key)=>{
    const matches=set[doc].filter(item=>item.key===key);
    assert.equal(matches.length,1,doc+" · "+key);
    return matches[0].value;
  };
  const entry=(doc,key)=>field(docs,doc,key);
  if(sample==="annual-household25") {
    const [north,south]=home.entityFilings, request={destination:"personal",authorized:true,compared:true};
    const pending={...south,status:"pending568"};
    const release=entityFilings=>TaxPdf.prepared({...home,entityFilings},docs,{},[],request);
    for(const bad of [undefined,[north],[north,north],[south,north],[north,{...south,status:"different"}],
        [north,{...south,status:"federal"}],[north,{...south,status:""}]])
      assert.throws(()=>release(bad),/partnership|south|north/);
    const filing={...home,entityFilings:[north,pending]};
    const set=release(filing.entityFilings);
    assert((await TaxPdf.comparePrepared(set,filing,docs,{},[],request)).matches);
    assert(!(await TaxPdf.comparePrepared(set,home,docs,{},[],request)).matches);
    const sets=TaxPdf.printSets(filing,docs);
    assert(!sets.federal.some(r=>r.spec));
    assert.equal(sets.california[sets.stateCount-1].doc,"CA540-568-02");
    assert.equal(sets.california[sets.stateCount].doc,"1040");
    const due=TaxPayments.balances(filing,docs).some(p=>p.rule.form==="CA540");
    assert(PaperReview.details(filing,docs,sets,"CA540",due?"paper":"").steps.some(s=>s.includes("1 unfiled LLC")));
    assert.equal(MemberFiling.pages({...home,entityFilings:[{...north,status:"pending568"},pending]},docs).length,2);
    const joint={...sameCompany,entityFilings:[{...north,status:"pending568"}]};
    assert.throws(()=>MemberFiling.pages(joint,docs),/Schedule E/);
    const same=structuredClone(docs);
    for(const k of ["name","ein"]) same.E.find(v=>v.key==="PB"+k).value=entry("E","PA"+k);
    const both=MemberFiling.pages(joint,same);
    assert.equal(both.length,1);
    assert.equal(both[0].details.filter(v=>v.startsWith("Member ")).length,2);
    TaxPdf.statement(both[0],"CA540");
    await save(".unfiled",set);
    await save(".unfiled-originals",TaxPdf.originals(filing,docs,{},[],"CA",true));
    fs.writeFileSync(process.argv[2]+".unfiled.pdf",TaxPdf.printCopy(filing,sets.california));
  }
  const seen=new Set();
  let lastCompany, lastMember;
  let caAddition=0,partnerships=0;
  const receipts=new Map();
  for(const [index,pair] of home.owners.entries()) {
    const [alias,recipient]=pair.split(":");
    const raw=JSON.parse(fs.readFileSync(process.argv[2]+"."+alias,"utf8"));
    assert.equal(raw.caseTitle,"business 2025 "+alias);
    assert(checkedBooks(raw));
    const reviewed=MemberReceipts.project({...raw,centerChoice:"electronic",zero704:true},{mode:"direct",verified:true});
    const differs=allocated && alias==="south";
    if(differs) assert.throws(()=>BusinessActivity.project(reviewed,{mode:"direct",verified:true}),/box 14C/);
    const trade=BusinessActivity.project(reviewed,{mode:"direct",verified:true,grossVerified:differs});
    assert.deepEqual(trade.reviewedGross,differs?[[21000,18000],[9000,12000]]:null);
    // Independent synthetic guarantee agreements. The second partner has only
    // related-person guarantees. Item D asks about that member personally.
    const note=(party,ref,amount)=>({party,ref,amount,type:"guarantee"});
    const rows=[
      {id:"K1-01",state:true,items:[note("member","Note A",180),note("member","Note B",300)]},
      {id:"K1-02",state:false,items:[note("related","Note A",120),note("related","Note B",200)]}
    ];
    const data=PartnerObligations.project(trade,{rows,verified:true});
    assert.throws(()=>PartnerObligations.project(trade,{rows,verified:false}),/Confirm/);
    for(const bad of [rows.slice(1),rows.slice().reverse(),[rows[0],rows[0]],
        [{...rows[0],state:null},rows[1]]])
      assert.throws(()=>PartnerObligations.project(trade,{rows:bad,verified:true}));
    for(const item of [note("member","note b",2),note("other","A",1),note("member","A",1.5),
        note("member","A",-1),note("related","123456789",1),note("member","<name>",1)]) {
      const bad=structuredClone(rows);
      bad[0].items[0]=item;
      assert.throws(()=>PartnerObligations.project(trade,{rows:bad,verified:true}));
    }
    // Code 14C is deliberately different for the second single-earner K-1.
    assert.deepEqual(data.activityShares,[18000,12000]);
    assert.throws(()=>BusinessActivity.project(reviewed,{mode:"direct"}),/Verify/);
    const manual=values=>BusinessActivity.project(reviewed,{mode:"entered",verified:true,values,grossVerified:differs});
    for(const bad of [[18000],[18000,11999],[11000,19000],[18000.01,11999.99],[NaN,12000]])
      assert.throws(()=>manual(bad));
    assert.deepEqual(manual([18000,12000]).activityShares,[18000,12000]);
    assert.throws(()=>manual([17000,13000]),/fixed interest/);
    const address={city:"Fresno",zip:"93701",street:"22 Example St"};
    const owner=person[recipient];
    const identity={
      company:{...address,name:person.shares[index].name,ein:person.shares[index].ein,
        sos:"20250000123"+index,activity:"Janitorial",product:"Office cleaning",code:"561720",
        caCode:"561720",started:"2021-04-07",caStarted:"2021-04-07",method:"cash"},
      signer:{phone:"559555010"+(index+1),email:alias+"@example.org"},
      representative:{...address,first:"Sam",last:"Lake",phone:"5595550100"},
      members:[{...person.address,name:[owner.first,owner.middle,owner.last].filter(Boolean).join(" "),ssn:owner.ssn,country:"United States",role:"manager"},
               {...address,name:"Other Partner",ssn:"56789012"+index,country:"United States",role:"otherMember"}]
    };
    const no=rows=>Object.fromEntries(rows.map(({id})=>[id,"no"]));
    const federal={...no(data.partnershipReview.scheduleB),timing:{date:"2026-03-16",extended:false},4:"yes",scope:"verified",authority:"verified"};
    const ca={...no(data.partnershipReview.form568),scope:"verified",N:"yes",distribution:"verified"};
    const notice={route:"small",scope:true,cutoff:true,
      partners:data.members.map((member,i)=>({member,request:"none",delivery:i?"sent":"attach"}))};
    const forms=prepare(data,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert.equal(field(forms,"CA568","phone"),identity.signer.phone);
    assert.equal(field(forms,"CA568","email"),identity.signer.email);
    assert.equal(field(forms,"1065","pr_phone"),"5595550100");
    const changedGross=structuredClone(forms);
    changedGross["K1-01"].find(e=>e.key==="14c").value="17000";
    assert.throws(()=>memberBundle(data,changedGross,identity,0),/14C/);
    if(differs) {
      assert.throws(()=>memberBundle({...data,reviewedGross:null},forms,identity,0),/14C/);
      const stale=structuredClone(data);
      stale.lines["K1-01"]["14c"]--;
      stale.lines["K1-02"]["14c"]++;
      assert.throws(()=>memberBundle(stale,forms,identity,0),/14C/);
      stale.lines["K1-02"]["14c"]++;
      assert.throws(()=>BusinessActivity.nonfarm(stale),/box 14/);
    }
    const remaining=PartnershipFiling.openItems(data,forms,true);
    assert.deepEqual(remaining,{"1065":[],CA568:[]});
    const incomplete=structuredClone(forms);
    incomplete["1065"]=forms["1065"].filter(e=>e.key!=="scheduleB33No" && e.key!=="K16b");
    incomplete.CA568=forms.CA568.filter(e=>e.key!=="caI1No");
    const missing=PartnershipFiling.openItems(data,incomplete,true);
    assert.match(missing["1065"].join(),/question 33/);
    assert.match(missing["1065"].join(),/K-2 and K-3/);
    assert.match(missing.CA568.join(),/questions I/);
    const route=(form,plan)=>PartnershipFiling.route(data,forms,form,plan,"");
    assert.equal(route("1065","below").address,undefined);
    assert.equal(route("1065","electronic").address,undefined);
    assert.equal(route("CA568","sent").address,undefined);
    assert.equal(route("CA568","waiver").address.at(-1),"Sacramento, CA 94257-0500");
    for(const bad of [{...data,centerChoice:"paper"}, {...data,members:data.members.slice(1)}])
        assert.throws(()=>PartnershipFiling.openItems(bad,forms,true));
    const value=(doc,key)=>field(forms,doc,key);
    const row="P"+"AB"[index], member="K1-01", state="CAK1-01", se="SE-"+recipient;
    const ein=value("1065","ein");
    assert(!seen.has(ein));
    seen.add(ein);
    for(const id of [value("CA568","ein"),value(member,"ein"),value(state,"ein"),
        entry("E",row+"ein"),entry("8995","ein"+index)]) assert.equal(id.replaceAll("-",""),identity.company.ein);
    for(const id of [value(member,"ssn"),value(state,"ssn"),entry(se,"ssn"),
        entry("1040",recipient==="spouse"?"spouseSsn":"ssn"),entry("CA540",recipient==="spouse"?"spouseSsn":"ssn")])
      assert.equal(id.replaceAll("-",""),owner.ssn);
    assert.equal(value("1065","name"),entry("E",row+"name"));
    assert.equal(value(member,"center"),"e-file");
    assert.equal(+value("1065","23"),+value(member,"1") + +value("K1-02","1"));
    assert.equal(+value("CA568","B23"),+value(state,"1d") + +value("CAK1-02","1d"));
    const amount=+value(member,"1") + +value(member,"4c");
    if(ordinary) {
      assert.deepEqual(home.serviceShares,[]);
      assert.equal(amount,12000);
      assert.equal(value(member,"4c"),"0");
    }
    assert.equal(+entry("E",row+"k"),amount);
    assert.equal(entry("8995","name"+index),identity.company.name);
    if(allocated) {
      assert.equal(+value(member,"14c"),home.memberGross[index]);
      assert.equal(+value(member,"14a"),amount);
      assert.equal(+entry("8995","B"+(index+1)),data.statements[0].Ordinary - [946,1103][index]);
    } else {
      assert.equal(entry(se,"2"),value(member,"14a"));
      assert.equal(+entry("8995","B"+(index+1)),data.statements[0].Ordinary - +entry(se,"13"));
    }
    partnerships+=amount;
    const addition=+value(state,"1c");
    assert.equal(addition,home.annualShares[index]);
    caAddition+=addition;
    const pages=attachmentPages(data,identity);
    const aj=pages.filter(p=>p.id.startsWith("ActivityAJ-"));
    assert.equal(aj.length,2);
    assert.equal(value(member,"codeAJ"),"AJ*");
    assert.equal(value(member,"statementAJ"),"STMT");
    assert.deepEqual(aj[0].rows.map(r=>r[1]),ordinary?[18000,6000,12000]:[18000,6000,12000,index?2000:3000]);
    assert.deepEqual(aj[1].rows.map(r=>r[1]),[12000,4000,8000]);
    const unconfirmed=prepare(reviewed,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert.match(PartnershipFiling.openItems(reviewed,unconfirmed,true)["1065"].join(),/code AJ/);
    const altered=structuredClone(aj[0]);
    altered.rows[0][1]++;
    for(const replacement of [[],[altered],[{...aj[1],id:aj[0].id}],[aj[0],aj[0]]]) {
      const corrupted=pages.flatMap(p=>p===aj[0]?replacement:[p]);
      assert.throws(()=>TaxPdf.bundle(data,forms,corrupted),/activity statement/);
      assert.throws(()=>TaxPdf.printSets(data,forms,{},corrupted));
    }
    for(const form of ["K1-01","CAK1-01"]) {
      for(const key of ["net704Begin","net704End"]) {
        assert.equal(value(form,key),"0");
        const missing=structuredClone(forms);
        missing[form]=missing[form].filter(row=>row.key!==key);
        assert.throws(()=>memberBundle(data,missing,identity,0),/704/);
        assert.throws(()=>TaxPdf.printSets(data,missing,{},pages),/704/);
      }
    }
    assert.throws(()=>TaxPdf.bundle({...data,zero704:false},forms,pages),/704/);
    const x=pages.filter(p=>p.id.startsWith("ObligationX-"));
    assert.equal(x.length,2);
    assert.deepEqual(x.map(page=>page.rows.map(r=>r[1])),[[180,300,480],[120,200,320]]);
    assert.equal(value(member,"obligation"),"1");
    assert.equal(value(member,"codeX"),"X*");
    assert.equal(value(member,"statementX"),"STMT");
    assert.equal(value(state,"memberObligation"),"Yes");
    assert(!forms["CAK1-02"].some(e=>e.key==="memberObligation"));
    for(const key of ["codeX","statementX","obligation","memberObligation"]) {
      const wrong=structuredClone(forms);
      const doc=key==="memberObligation"?state:member;
      wrong[doc]=wrong[doc].filter(e=>e.key!==key);
      assert.throws(()=>memberBundle(data,wrong,identity,0),/obligation|box 20/);
    }
    const changed=structuredClone(x[0]);
    changed.rows[0][1]++;
    for(const replacement of [[],[changed],[{...x[1],id:x[0].id}],[x[0],x[0]]]) {
      const altered=pages.flatMap(p=>p===x[0]?replacement:[p]);
      assert.throws(()=>TaxPdf.originals(data,forms,{},altered,"US",true),/code X|statement/);
    }
    const wrongCode=structuredClone(forms);
    wrongCode[member].find(e=>e.key==="codeAJ").value="Z*";
    assert.throws(()=>memberBundle(data,wrongCode,identity,0),/box 20/);
    assert.throws(()=>TaxPdf.bundle(data,forms,pages.filter(p=>p.id!=="ScheduleK-AJ")),/activity statement/);
    // A non-QBI trade uses the first entry in box 20.
    const singleCode={...data,statements:[]};
    const plain=prepare(singleCode,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert.equal(field(plain,member,"codeZ"),"AJ*");
    assert.equal(field(plain,member,"codeAJ"),"X*");
    assert(!plain[member].some(e=>e.key==="codeX"));
    const only={...singleCode,activityShares:undefined};
    const first=prepare(only,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert.equal(field(first,member,"codeZ"),"X*");
    memberBundle(only,first,identity,0);
    const clearObligations=PartnerObligations.project(trade,{verified:true,rows:rows.map(row=>({...row,state:false,items:[]}))});
    const none=prepare(clearObligations,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert(!none[member].some(e=>["codeX","obligation"].includes(e.key)));
    memberBundle(clearObligations,none,identity,0);
    memberBundle(singleCode,plain,identity,0);
    TaxPdf.printSets(singleCode,plain,{},attachmentPages(singleCode,identity));
    const sets=TaxPdf.printSets(data,forms,{},pages);
    const suffix=".linked-"+alias;
    const release={compared:true,authorized:true,destination:"1065"};
    if(sample==="ordinary25") {
      // First K-1 delivery in December, no applicable deadline relief. Both members
      // receive notices with this first delivery. Charges are synthetic user inputs.
      const timing={date:"2026-12-15",extended:true};
      const late={...federal,timing,4:"no"};
      const domestic={...notice,route:"domestic",partners:notice.partners.map(r=>({...r,delivery:"attach"}))};
      const state={answers:ca,applied:0,charges:[33,57][index],chargesVerified:true};
      const generate=(answers=late,decision=domestic,adjustment=state)=>
        prepare(data,identity,{reporting:"yes"},undefined,answers,adjustment,undefined,decision);
      assert.throws(()=>generate({...late,33:"yes",timely:"verified"}),/Schedule B-2/);
      assert.throws(()=>generate({...late,4:"yes"}),/question 4/);
      assert.throws(()=>generate({...late,4:"yes",timing:{...timing,delivered:true}}),/question 4/);
      const earlier={...domestic,partners:domestic.partners.map(r=>({...r,delivery:"sent"}))};
      assert(generate({...late,4:"yes",timing:{...timing,delivered:true}},earlier)["1065"].some(e=>e.key==="scheduleB4Yes"));
      assert.throws(()=>generate(late,notice),/question 4/);
      for(const delta of [{charges:-1},{charges:1.1},{charges:"33"},{charges:100000000},{chargesVerified:false}])
        assert.throws(()=>generate(late,domestic,{...state,...delta}),/line 20/);
      const zero=generate(late,domestic,{...state,charges:0});
      assert(!zero.CA568.some(r=>["20","21"].includes(r.key)));
      const rows=generate(), settled=californiaPaymentReview(data,{...state,annualVerified:true},timing);
      assert.match(TaxPayments.balances(californiaPaymentReview(data,state,timing),rows)[0].blocked,/allocation/);
      for(const key of ["20","21"]) assert.equal(+field(rows,"CA568",key),state.charges);
      assert.equal(rows.B2,undefined);
      for(const key of ["K16b","scheduleB4No","scheduleB33No","pr_phone"])
        assert(rows["1065"].some(r=>r.key===key));
      assert.deepEqual(PartnershipFiling.openItems(settled,rows,true),{"1065":[],CA568:[]});
      assert.match(PartnershipFiling.openItems({...data,checkLlcCharges:true},forms,true).CA568.join(),/line 20/);
      const mail=payment=>PartnershipFiling.route(settled,rows,"CA568","waiver",payment);
      assert.equal(mail("paper").address.at(-1),"Sacramento, CA 94257-0501");
      assert.equal(mail("online").address.at(-1),"Sacramento, CA 94257-0500");
      assert.equal(mail("efile").address,undefined);
      const payment={method:"efile",phone:identity.signer.phone,confirmed:true,amount:state.charges};
      const voucher=(input,docs=rows)=>TaxPayments.voucher(input,docs,"CA3588",payment);
      assert.throws(()=>voucher(data),/latest calculation/);
      assert.throws(()=>voucher(settled,zero),/latest calculation/);
      assert.throws(()=>voucher({...settled,checkLlcCharges:true}),/unpaid balance/);
      await save(suffix+".late-payment",voucher(settled));
      // North qualifies to mail its federal original. South reaches the threshold.
      // California remains electronic for both, independent of the federal route.
      const counts={income:1,information:index===0?8:9,employment:0,excise:0,other:0};
      const paperBasis={year:2025,kind:"below",counts,members:2,verified:true};
      const candidate={...data,centerChoice:"paper",paperBasis};
      let finalData=settled, finalRows=rows;
      const printed=()=>prepare(candidate,identity,{reporting:"yes"},undefined,late,state,undefined,domestic);
      if(alias==="north") {
        finalRows=printed();
        finalData=californiaPaymentReview(candidate,{...state,annualVerified:true},timing);
        assert.deepEqual(PartnershipFiling.openItems(finalData,finalRows,true),{"1065":[],CA568:[]});
        assert.equal(PartnershipFiling.route(finalData,finalRows,"1065","below","").address.at(-1),"Ogden, UT 84201-0011");
        const printRequest={...release,destination:"1065",plan:"below"};
        const print=(d,r,overrides)=>TaxPdf.paperK1(d,r,pages,{...printRequest,...overrides});
        await assert.rejects(print(settled,rows),/paper filing plan/);
        await assert.rejects(print(finalData,finalRows,{authorized:false}),/Confirm/);
        await assert.rejects(print(finalData,finalRows,{plan:"waiver"}),/paper filing plan/);
        await assert.rejects(print(finalData,rows),/item C/);
        await assert.rejects(print({...finalData,obligations:null},finalRows),/outstanding/);
        assert.deepEqual(Buffer.from(TaxPdf.blankK1(finalData)),Buffer.from(finalData.originals.K1.bytes,"base64"));
        assert.equal(PartnershipFiling.route(finalData,finalRows,"CA568","below","").address,undefined);
        for(const code of ["K1-01","K1-02"]) {
          assert.equal(field(finalRows,code,"center"),"Ogden, UT");
          assert.deepEqual(finalRows[code].filter(r=>r.key!=="center"),rows[code].filter(r=>r.key!=="center"));
        }
        for(const code of ["1065","CA568","CAK1-01","CAK1-02"]) assert.deepEqual(finalRows[code],rows[code]);
        assert.throws(()=>TaxPdf.prepared(finalData,rows,{},pages,{...release,destination:"LLC"},domestic),/item C/);
      } else {
        assert.throws(printed,/requires e-filing/);
        assert.equal(PartnershipFiling.route(finalData,finalRows,"1065","below","").address,undefined);
      }
      await save(suffix+".late-LLC",TaxPdf.prepared(finalData,finalRows,{},pages,{...release,destination:"LLC"},domestic));
      // Charges belong only to the filing LLC. K-1 income, basis and household amounts cannot change.
      for(const code of ["K1-01","K1-02","CAK1-01","CAK1-02"]) assert.deepEqual(rows[code],forms[code]);
      assert(!data.lines.CA568["20"] && !data.lines.CA568["21"]);
    }
    const attachments=(request,items=pages,docs=forms)=>TaxPdf.supporting(data,docs,items,request);
    for(const refusal of [null,{}, {...release,compared:false},{...release,authorized:false},
        {...release,destination:"K1-00"},{...release,destination:"CAK1-01"},{...release,destination:"1065/.."}])
      assert.throws(()=>attachments(refusal));
    assert.throws(()=>attachments(release,pages,incomplete),/outstanding/);
    for(const id of ["StatementA-01","ScheduleK-20c"]) {
      const wrong=structuredClone(pages);
      wrong.find(item=>item.id===id).rows[0][1]++;
      assert.throws(()=>attachments(release,wrong),/Regenerate|statement/);
    }
    const incorrect=structuredClone(forms);
    incorrect["K1-01"].find(e=>e.key==="member").value="Another Partner";
    assert.throws(()=>attachments(release,pages,incorrect));
    const anonymous=prepare(data,null,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
    assert.throws(()=>TaxPdf.supporting(data,anonymous,attachmentPages(data,null),release));
    for(const destination of ["1065","CA568","K1-01","K1-02"])
      await save(suffix+".sheets-"+destination,attachments({...release,destination}));
    const pack=(destination,records=forms,sheets=pages)=>TaxPdf.prepared(data,records,{},sheets,{...release,destination},notice);
    for(const invalid of ["1065","CA568","K1-03","personal"]) assert.throws(()=>pack(invalid));
    assert.throws(()=>pack("LLC",incomplete),/outstanding/);
    assert.throws(()=>pack("K1-01",incorrect));
    assert.throws(()=>pack("LLC",anonymous,attachmentPages(data,null)));
    assert.throws(()=>pack("LLC",forms,pages.slice(1)));
    const packet=pack("K1-01"), second=pack("K1-02"), company=pack("LLC");
    // The two LLCs use identical default filenames. Never treat one export
    // or another partner's schedules as the current recipient's packet.
    const compare=(file,destination,options={})=>TaxPdf.comparePrepared(file,data,forms,{},pages,
      {...release,destination,...options},notice);
    assert.deepEqual(await compare(company,"LLC"),{matches:true,pdfs:18});
    assert.deepEqual(await compare(packet,"K1-01"),{matches:true,pdfs:9});
    assert.deepEqual(await compare(second,"K1-02"),{matches:true,pdfs:8});
    await assert.rejects(compare(company,"LLC",{authorized:false}));
    await assert.rejects(compare(company,"LLC",{compared:false}));
    assert(!(await compare(second,"K1-01")).matches);
    if(index) {
      assert(!(await compare(lastCompany,"LLC")).matches);
      assert(!(await compare(lastMember,"K1-01")).matches);
    }
    lastCompany=company; lastMember=packet;
    // Same file length, valid ZIP directory and PDF appearances. Only
    // one amount changes. Never accept stale entries from a prior save.
    const earlier=structuredClone(forms);
    earlier[state].find(row=>row.key==="19dCA").value="3721";
    const stale=pack("LLC",earlier);
    assert.equal(stale.size,company.size);
    assert.deepEqual(await compare(stale,"LLC"),{matches:false});
    for(const [key,file] of [["LLC",company],["K1-01",packet],["K1-02",second]])
      await save(suffix+".filled-"+key,file);
    // Pass the actual member-only download to the household, including the case
    // where two different K-1s refer to the same adult and use one Schedule SE.
    const read=(file,adult=owner.ssn,kit=home)=>MemberMatch.compare(kit,index,adult,file);
    const distribution={ordinary:12000,addition:480,contributed:1200,increase:0,cash:3600,code:ordinary?"A":"F",deemed:120};
    const compared=await read(packet);
    receipts.set(index,compared.receipts);
    assert.deepEqual(compared,{name:identity.company.name,ein:identity.company.ein,receipts:1800000,gross:18000,obligations:480,distribution});
    const {federal:usBasis,california:caBasis}=MemberBasis.calculate(distribution,"6600","6500");
    assert.deepEqual(usBasis,{opening:6600,contributed:1200,increase:0,income:12000,before:19800,cash:3600,
      deemed:120,expense:0,excess:0,closing:16080,covered:true});
    assert.deepEqual(caBasis,{...usBasis,opening:6500,income:12480,before:20180,expense:480,closing:15980});
    const large={...distribution,cash:14000};
    const limit=MemberBasis.calculate(large,"920","920");
    assert.equal(limit.federal.closing,0);
    assert(limit.federal.covered && limit.california.covered);
    const short=MemberBasis.calculate(large,"919","0");
    assert.equal(short.federal.excess,1);
    assert.equal(short.california.excess,440);
    assert(!short.federal.covered && !short.california.covered);
    assert(!MemberBasis.calculate(large,"920","919").california.covered);
    for(const invalid of ["","-1","01","1.1"," 2","3e2","100000000"]) {
      assert.equal(MemberBasis.calculate(distribution,invalid,"0"),null);
      assert.equal(MemberBasis.calculate(distribution,"0",invalid),null);
    }
    const usFields=Object.fromEntries(forms[member].map(e=>[e.key,e.value]));
    const caFields=Object.fromEntries(forms[state].map(e=>[e.key,e.value]));
    const parse=(us,ca)=>MemberBasis.read(home.assembly.memberMatch.distributions,us,ca,12000,480);
    const increasing=structuredClone(usFields);
    delete increasing.amount19Second; delete increasing.code19Second;
    increasing.D5="750";
    assert.deepEqual(parse(increasing,{...caFields,D5:"750","19bFed":"3600","19dCA":"3600"}),
      {...distribution,increase:150,deemed:0});
    const debtOnly={...increasing,L5:"0",D5:"480",code19:"D",amount19:"120"};
    assert.deepEqual(parse(debtOnly,{...caFields,L5:"0","19bFed":"120","19dCA":"120"}),
      {...distribution,cash:0,code:""});
    for(const bad of [{code19:"B"},{code19Second:"A"},{amount19:"3601"},{amount19Second:undefined},
      {amount19Second:"121"},{D4:"0"},{L5:"0"},{L2:"1300"},{D0:"100"}])
      assert.throws(()=>parse({...usFields,...bad},caFields),/distribution/);
    for(const bad of [{"19dCA":"3600"},{"19bFed":"3840"},{D5:"0"},{L2:undefined},{L4:"2"}])
      assert.throws(()=>parse(usFields,{...caFields,...bad}),/distribution/);
    // Rebuild the archive with intact K-1s and valid CRCs. The printed
    // statements themselves must belong to this recipient and these amounts.
    const alter=(kind,change,copies=forms)=>TaxPdf.zip(add=>{
      add("Federal/001-K1-01.pdf",TaxPdf.fill(data,member,copies[member]));
      add("California/001-CAK1-01.pdf",TaxPdf.fill(data,state,copies[state]));
      for(const [type,folder,form,n] of [["StatementA","Federal","1065",2],["ActivityAJ","Federal","1065",3],
        ["ObligationX","Federal","1065",4],["CAReceipts","California","568",2]]) {
        if(type==="ObligationX" && !copies[member].some(e=>e.key==="obligation")) continue;
        const page=structuredClone(pages.find(p=>p.id===type+"-01"));
        if(type===kind && !change) continue;
        if(type===kind) change(page);
        add(folder+"/00"+n+"-"+page.id+".pdf",TaxPdf.statement(page,form));
      }
      add("START.txt",new Uint8Array([1]));
    });
    // The PDFs themselves must match even if all the unrelated entries and
    // statements still agree. Issue a fresh archive with valid CRCs.
    for(const [kind,key] of [[member,"amount19Second"],[state,"19dCA"]]) {
      const tampered=structuredClone(forms);
      tampered[kind].find(e=>e.key===key).value="121";
      await assert.rejects(read(alter(null,null,tampered)),/box 19/);
    }
    await read(alter(null,null));
    // A fully reviewed member export always has AJ and California receipts.
    // Dropping a required statement together with its markers must fail.
    const noActivity=structuredClone(none);
    noActivity[member]=noActivity[member].filter(e=>!["codeAJ","statementAJ"].includes(e.key));
    await assert.rejects(read(alter("ActivityAJ",null,noActivity)),/statement/);
    const noReceipts=structuredClone(forms);
    noReceipts[state]=noReceipts[state].filter(e=>!["20cFed","20cCA"].includes(e.key));
    await assert.rejects(read(alter("CAReceipts",null,noReceipts)),/statement/);
    // A member without a payment obligation has no code X statement.
    const clean=TaxPdf.prepared(clearObligations,none,{},attachmentPages(clearObligations,identity),
      {...release,destination:member},notice);
    assert.equal((await read(clean)).obligations,null);
    if(!allocated && !home.rentalQbi.length) {
      // A member without a QBI statement has AJ first, X second.
      const shifted=TaxPdf.prepared(singleCode,plain,{},attachmentPages(singleCode,identity),
        {...release,destination:member},notice);
      // A manual worksheet makes no claim to use that member's Statement A.
      // A confirmed link must fail even when the rest of both K-1s matches.
      await assert.rejects(read(shifted),/entries differ/);
      const result=await read(shifted,owner.ssn,manualHome);
      await save(suffix+".no-statement-a",shifted);
      assert.equal(result.gross,18000);
      assert.equal(result.obligations,480);
    }
    if(!index && sample==="rental-qbi25") await save(suffix+".missing-activity",alter("ActivityAJ",null));
    for(const type of ["ActivityAJ","ObligationX","StatementA","CAReceipts"]) {
      await assert.rejects(read(alter(type,null)),/statement/);
      await assert.rejects(read(alter(type,p=>p.rows[0][1]++)),/statement/);
      await assert.rejects(read(alter(type,p=>p.details[1]+=" Other")),/statement/);
    }
    // Totals alone cannot establish that all recognized obligations were
    // listed once, or that an activity statement reports the right boxes.
    await assert.rejects(read(alter("ObligationX",p=>p.rows[1][0]=p.rows[0][0])),/statement/);
    await assert.rejects(read(alter("ObligationX",p=>p.rows.at(-1)[1]++)),/statement/);
    await assert.rejects(read(alter("ActivityAJ",p=>p.rows[1][1]++)),/statement/);
    await assert.rejects(read(alter("ActivityAJ",p=>p.rows[2][1]++)),/statement/);
    if(!ordinary) await assert.rejects(read(alter("ActivityAJ",p=>p.rows.pop())),/statement/);
    for(const [key,value] of [["codeAJ","Z*"],["statementX","OTHER"],["obligation",null]]) {
      const copies=structuredClone(forms);
      if(value===null) copies[member]=copies[member].filter(r=>r.key!==key);
      else copies[member].find(r=>r.key===key).value=value;
      await assert.rejects(read(alter(null,null,copies)),/statement/);
    }
    await assert.rejects(read(second),/recipient/);
    await assert.rejects(read(company),/one member/);
    await assert.rejects(read(packet,"345678901"),/recipient/);
    for(const key of ["annualShares","memberEarnings",...(allocated?["memberGross"]:[])]) {
      const entries=[...home[key]];
      entries[index]++;
      await assert.rejects(read(packet,owner.ssn,{...home,[key]:entries}),/entries differ/);
    }
    const staleShares=structuredClone(home.serviceShares);
    // Keep net income constant while changing just the box 1 / 4a split.
    if(ordinary) staleShares[index]={Ordinary:11999,Payment:1};
    else {
      staleShares[index].Ordinary++;
      staleShares[index].Payment--;
    }
    await assert.rejects(read(packet,owner.ssn,{...home,serviceShares:staleShares}),/entries differ/);
    const damaged=new Uint8Array(await packet.arrayBuffer());
    damaged[64]^=1;
    await assert.rejects(read(new Blob([damaged])),/one member/);
    // A valid ZIP and a real text field do not suffice if the displayed PDF
    // ink has changed since the original was prepared.
    const pdf=TaxPdf.fill(data,member,forms[member]);
    const offset=Buffer.from(pdf).indexOf(" Tj",data.originals.K1.length);
    assert(offset>0);
    pdf[offset+2]=0x4a;
    const edited=TaxPdf.zip(add=>{
      add("Federal/001-K1-01.pdf",pdf);
      add("California/001-CAK1-01.pdf",TaxPdf.fill(data,state,forms[state]));
      add("START.txt",new Uint8Array([1]));
    });
    await assert.rejects(read(edited),/one member/);
    // A member packet must match the reviewed K-3 instructions. A proposed
    // Schedule B-2 decision cannot assert a filed election.
    const memberRequest={...release,destination:"K1-01"};
    for(const bad of [null, {...notice,scope:false}, {...notice,partners:[...notice.partners].reverse()},
        {...notice,partners:notice.partners.map(p=>({...p,request:"early"}))}])
      assert.throws(()=>TaxPdf.prepared(data,forms,{},pages,memberRequest,bad));
    const final={filed:true,authorized:true};
    assert.throws(()=>TaxPdf.electionNotice(data,forms,0,final));
    const elect={...federal,33:"yes",authority:undefined,eligible:"verified",timely:"verified",elect:"verified",notice:"verified"};
    const roster=prepare(data,{...identity,representative:null},{reporting:"yes"},undefined,elect,{answers:ca,applied:0},undefined,notice);
    for(const bad of [null,{}, {...final,filed:false},{...final,authorized:false}])
      assert.throws(()=>TaxPdf.electionNotice(data,roster,0,bad));
    for(const key of ["name","ein","partner0","ssn0","type0"]) {
      const changed=structuredClone(roster);
      changed.B2.find(row=>row.key===key).value="mismatch";
      assert.throws(()=>TaxPdf.electionNotice(data,changed,0,final));
    }
    for(const i of data.members.keys()) await save(suffix+".election-"+i,TaxPdf.electionNotice(data,roster,i,final));
    const combined=pages.find(page=>page.id==="CAReceipts-01");
    assert.equal(combined.details.length,8);
    assert.equal(combined.rows.length,4);
    const oversized=structuredClone(combined);
    oversized.details.push("Overflow");
    assert.throws(()=>TaxPdf.noticePdf(oversized),/layout/);
    for(const i of data.members.keys()) await save(suffix+".member-"+i,memberBundle(data,forms,identity,i));
    await save(suffix,TaxPdf.bundle(data,forms,pages));
    for(const code of ["US","CA"])
      await save(suffix+"."+code+".zip",TaxPdf.originals(data,forms,{},pages,code,true));
    assert.throws(()=>TaxPdf.originals(data,forms,{},pages.slice(1),"US",true));
    assert.throws(()=>TaxPdf.originals(data,wrongCode,{},pages,"US",true),/box 20/);
    for(const [code,group] of [["US",sets.federal],["CA",sets.california]])
      fs.writeFileSync(process.argv[2]+suffix+"."+code+".pdf",TaxPdf.printCopy(data,group));
    fs.writeFileSync(process.argv[2]+suffix+".json",JSON.stringify(
      Object.fromEntries(Object.entries(forms).map(([key,entries])=>[key,xfdf(key,entries)]))));
  }
  for(const letter of ["A","B"]) assert.equal(entry("E",letter+"18"),entry("4562-"+letter,"22"));
  if(allocated) {
    assert.equal(+entry("SE-primary","2"),partnerships);
    assert.equal(+entry("SE-primary","13"),2049);
  }
  assert.equal(partnerships,+entry("E","32"));
  assert.equal(partnerships + +entry("E","26"),+entry("1040","8"));
  assert.equal(caAddition,+entry("CAAdj","I5C"));
  // Use the two real, independently matched member packets. The California
  // business decision for each rental is separate from federal section 199A.
  const trade={kind:"activities",receipts,include:["yes","yes"]};
  const project=(review,base=home)=>MinimumTax.calculate(base,[],review).ca;
  const excluded=ordinary?48264:52911;
  assert.equal(project(trade)["17"],excluded);
  assert.equal(project({...trade,include:["yes","no"]})["17"],excluded-12500);
  assert.equal(project({...trade,include:["no","no"]})["17"],excluded-25000);
  for(const include of [[],["yes"],["yes",""],["no","maybe"]])
    assert.throws(()=>project({...trade,include}),/each rental/);
  assert.throws(()=>project({...trade,receipts:new Map([[0,1800000]])}),/confirm each/);
  for(const [extra,expected] of [[0,0],[-1,excluded]]) {
    const exact=new Map([[0,1800000],[1,93400000+extra]]);
    assert.equal(project({...trade,receipts:exact})["17"],expected);
  }
  for(const [form,key] of [["CAAdj","I5C"],["E","32"],["S1","15"],["E","A21"]]) {
    const stale=structuredClone(home);
    stale.lines[form][key]++;
    assert.throws(()=>project(trade,stale),/confirm each/);
  }
  assert.equal(+entry("1040","11b")+caAddition,+entry("CA540","17"));
  assert.deepEqual([+entry("1040","37"),+entry("CA540","114")],corrected?[213,4459]:ordinary?[113,4409]:[sample==="rental-qbi25"?1859:sample==="rental-allocate25"?2409:2959,4841]);
  if(ordinary || sample.startsWith("rental-")) {
    assert.deepEqual(home.rentalQbi,[!allocated,true]);
    assert.equal(+entry("1040","13a"),ordinary?9461:allocated?6890:9390);
    assert.equal(+entry("8995","B3"),+entry("E",allocated?"B21":"A21"));
    if(!allocated) assert.equal(+entry("8995","B4"),+entry("E","B21"));
  }
  return trade;
}
