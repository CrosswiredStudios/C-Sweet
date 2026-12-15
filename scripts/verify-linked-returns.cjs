// Three independent, synthetic agent exports. Use consistent private identities
// across all six returns and compare the printed values to the editable PDFs.
async function checkLinkedReturns(home,docs,person,save) {
  const allocated=process.argv[3]==="allocate25";
  if(!allocated && process.argv[3]!=="annual-household25") return;
  const fs=require("node:fs");
  assert.deepEqual(home.owners,["north:primary",allocated?"south:primary":"south:spouse"]);
  if(allocated) {
    assert.deepEqual(home.memberGross,[18000,21000]);
    assert.equal(docs["SE-spouse"],undefined);
    const duplicate=structuredClone(person);
    duplicate.shares[1].ein=duplicate.shares[0].ein;
    assert.throws(()=>schedule(home,duplicate,()=>{},"",""),/distinct partnership/);
  }
  assert.deepEqual(home.properties,["birch","loft"]);
  assert.equal(home.kids,2);
  const field=(set,doc,key)=>{
    const matches=set[doc].filter(item=>item.key===key);
    assert.equal(matches.length,1,doc+" · "+key);
    return matches[0].value;
  };
  const entry=(doc,key)=>field(docs,doc,key);
  const seen=new Set();
  let caAddition=0,partnerships=0;
  for(const [index,pair] of home.owners.entries()) {
    const [alias,recipient]=pair.split(":");
    const raw=JSON.parse(fs.readFileSync(process.argv[2]+"."+alias,"utf8"));
    assert.equal(raw.caseTitle,"business 2025 "+alias);
    assert(checkedBooks(raw));
    const data=MemberReceipts.project({...raw,centerChoice:"electronic"},{mode:"direct",verified:true});
    const address={city:"Fresno",zip:"93701",street:"22 Example St"};
    const owner=person[recipient];
    const identity={
      company:{...address,name:person.shares[index].name,ein:person.shares[index].ein,
        sos:"20250000123"+index,activity:"Janitorial",product:"Office cleaning",code:"561720",
        caCode:"561720",started:"2021-04-07",caStarted:"2021-04-07",method:"cash"},
      representative:{...address,first:"Sam",last:"Lake",phone:"5595550100"},
      members:[{...person.address,name:[owner.first,owner.middle,owner.last].filter(Boolean).join(" "),ssn:owner.ssn,country:"United States",role:"manager"},
               {...address,name:"Other Partner",ssn:"56789012"+index,country:"United States",role:"otherMember"}]
    };
    const no=rows=>Object.fromEntries(rows.map(({id})=>[id,"no"]));
    const federal={...no(data.partnershipReview.scheduleB),4:"yes",scope:"verified",authority:"verified"};
    const ca={...no(data.partnershipReview.form568),scope:"verified",N:"yes",distribution:"verified"};
    const notice={route:"small",scope:true,cutoff:true,
      partners:data.members.map(member=>({member,request:"none",delivery:"sent"}))};
    const forms=prepare(data,identity,{reporting:"yes"},undefined,federal,{answers:ca,applied:0},undefined,notice);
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
    const sets=TaxPdf.printSets(data,forms,{},pages);
    const suffix=".linked-"+alias;
    const combined=pages.find(page=>page.id==="CAReceipts-01");
    assert.equal(combined.details.length,8);
    assert.equal(combined.rows.length,4);
    const oversized=structuredClone(combined);
    oversized.details.push("Overflow");
    assert.throws(()=>TaxPdf.noticePdf(oversized),/layout/);
    for(const i of data.members.keys()) await save(suffix+".member-"+i,memberBundle(data,forms,identity,i));
    await save(suffix,TaxPdf.bundle(data,forms,pages));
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
  assert.equal(+entry("1040","11b")+caAddition,+entry("CA540","17"));
  assert.deepEqual([+entry("1040","37"),+entry("CA540","114")],[2959,4841]);
}
