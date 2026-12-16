"""Test field transfers against the government originals. Synthetic evidence only."""
import argparse
import base64
import hashlib
import io
import json
import logging
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as et
import zipfile

from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src/CSweet.TaxEngine.Forms/OfficialTransfer2025.html"
BLANKS = {"8959":"f8959", "8960":"f8960", "B":"f1040sb", "A":"f1040sa", "CAAdj":"ca540-ca", "B2":"f1065sb2", "B1":"f1065sb1", "4562":"f4562", "S2":"f1040s2", "S3":"f1040s3", "SE":"f1040sse", "1040":"f1040", "8812":"f1040s8", "CA540":"ca540", "EIC":"f1040sei",
          "S1":"f1040s1", "S1A":"f1040s1a", "E":"f1040se", "8995":"f8995", "1065":"f1065", "K1":"f1065sk1",
          "CA568":"ca568", "CAK1":"ca568-k-1", "8582":"f8582", "CA3801":"ca3801"}
NS = "{http://ns.adobe.com/xfdf/}"
ARCHIVE_TEST = "".join(Path(__file__).with_name(file).read_text(encoding="utf-8")
                       for file in ["verify-linked-returns.cjs", "verify-member-receipts.cjs", "verify-social-security.cjs", "verify-dependents.cjs", "verify-installments.cjs", "verify-residence.cjs", "verify-payments.cjs", "verify-refund.cjs", "verify-minimum-tax.cjs", "verify-care.cjs"]) + r"""
const checkArchives=async(data,docs,person)=>{
    const pages=attachmentPages(data,person);
    const fs=require("node:fs");
    async function save(suffix,file) {
        fs.writeFileSync(process.argv[2]+suffix,Buffer.from(await file.arrayBuffer()));
    }
    const linkedActivities=await checkLinkedReturns(data,docs,person,save);
    checkDependents(data,person);
    await checkSocialSecurity(data,person,save);
    await checkMemberReceipts(data,person,save);
    checkInstallments(data);
    await checkResidence(data,person,save);
    await checkCare(data,person,save);
    await checkMinimumTax(data,person,save,linkedActivities);
    await checkRefund(data,docs,save);
    await checkPayments(data,docs,person,save);
    await save("",TaxPdf.bundle(data,docs,pages));
    const sets=TaxPdf.printSets(data,docs,{},pages);
    for(const code of ["US","CA"])
        await save("."+code+".zip",TaxPdf.originals(data,docs,{},pages,code,!!person));
    assert.throws(()=>TaxPdf.originals(data,docs,{},pages,"other",!!person));
    if(!data.business) {
        const request={destination:"personal",compared:true,authorized:true};
        const pack=(values=docs,options=request)=>TaxPdf.prepared(data,values,{},pages,options);
        for(const refusal of [{...request,compared:false},{...request,authorized:false},{...request,destination:"LLC"}])
          assert.throws(()=>pack(docs,refusal));
        const wrong=structuredClone(docs);
        wrong.CA540.find(e=>e.key==="ssn").value="111-22-3333";
        assert.throws(()=>pack(wrong),/household IDs/);
        assert.throws(()=>pack({...docs,"1040":docs["1040"].filter(e=>e.key!=="ssn")}));
        await save(".filled-personal",pack());
        const mail=(form,method)=>PaperReview.details(data,docs,sets,form,method);
        const due=TaxPayments.balances(data,docs);
        assert.throws(()=>mail("CA568","paper"));
        for(const form of ["1040","CA540"]) {
            const federal=form==="1040";
            const owing=due.some(e=>e.rule.form===form);
            const route=mail(form,owing?(federal?"check":"paper"):"");
            assert.equal(route.address.at(-1),federal?
                (owing?"Louisville, KY 40293-1000":"Ogden, UT 84201-0002"):
                (owing?"Sacramento, CA 94267-0001":"Sacramento, CA 94240-0001"));
            assert.equal(route.steps.some(s=>s.includes("Both spouses")),data.joint);
            if(!federal) assert.equal(route.steps.some(s=>s.includes("Include the updated federal")),sets.copy);
            if(owing) {
                for(const invalid of ["","efile","other"]) assert(!mail(form,invalid).address);
                for(const pay of ["paid","online"]) {
                    const review=mail(form,pay);
                    if(federal) assert.equal(review.address.at(-1),"Ogden, UT 84201-0002");
                    else assert(review.stop.includes("Confirm the destination"));
                }
            } else assert.throws(()=>mail(form,"paper"));
        }
    } else assert.throws(()=>PaperReview.details(data,docs,sets,"CA540","paper"));
    for(const [suffix,group] of [["US",sets.federal],["CA",sets.california]]) {
        fs.writeFileSync(process.argv[2]+"."+suffix+".pdf",TaxPdf.printCopy(data,group));
    }
    if(!data.business) {
        assert.equal(pages.length,0);
        if(docs.EIC) {
            const blank=TaxPdf.printSets(data,{...docs,EIC:[]});
            assert.deepEqual(blank.federal.find(f=>f.doc==="EIC").pages,[1]);
            assert.deepEqual(blank.california.find(f=>f.doc==="EIC").pages,[1]);
        }
        assert.throws(()=>TaxPdf.printSets(data,{...docs,CA540:[]}));
        assert.throws(()=>TaxPdf.printSets(data,{...docs,CA540:null}));
        assert.throws(()=>TaxPdf.printSets(data,{...docs,extra:[]}));
        assert.throws(()=>TaxPdf.printSets(data,docs,{"1040":true}));
        assert.throws(()=>TaxPdf.printSets({...data,assembly:{...data.assembly,federal:data.assembly.federal.slice(1)}},docs));
        const main=sets.federal[0], item=main.entries[0];
        for(const bad of [[...main.entries,item],[{...item,name:"Unknown"}],[{...item,value:"\0"}]])
            assert.throws(()=>TaxPdf.printCopy(data,[{...main,entries:bad}]));
        if(docs["8582"]) {
            // Verify the exceptions independently of the full packet. Both
            // forms must stay in the editable originals after an election.
            if(data.annualShares.length || data.differingPrior || data.differingBasis) {
                assert.deepEqual(TaxPdf.optionalLossForms(data),[]);
                assert.throws(()=>TaxPdf.printSets(data,docs,{CA3801:true}));
            }
            const example={...data,annualShares:[],differingPrior:false,differingBasis:false,properties:["birch"],lines:{...data.lines,
                "8582":{"1c":0,"1d":-5500,"9":5500,"6":100000}}};
            const omit={"8582":true,CA3801:true};
            assert(!TaxPdf.printSets(example,docs,omit).california.some(i=>omit[i.doc]));
            const reduced=Buffer.from(await TaxPdf.originals(example,docs,omit,[],"CA",true).arrayBuffer());
            for(const id of Object.keys(omit)) assert(!reduced.includes("/"+id+".xfdf"));
            example.lines["8582"]["6"]++;
            assert.deepEqual(TaxPdf.optionalLossForms(example),["CA3801"]);
            example.lines["8582"]["6"]--;
            example.lines["8582"]["1c"]=10;
            assert.throws(()=>TaxPdf.printSets(example,docs,omit));
            example.lines["8582"].VTa=10;
            assert.deepEqual(TaxPdf.optionalLossForms(example),[]);
            assert(docs["8582"] && docs.CA3801);
        }
        return;
    }
    assert.equal(sets.copy,false);
    const unnamed=TaxPdf.printSets({...data,caseTitle:"business 2025"},docs,{},pages);
    assert.deepEqual(unnamed.federal.map(f=>f.doc),sets.federal.map(f=>f.doc));
    assert.throws(()=>TaxPdf.printSets({...data,caseTitle:"business 2024"},docs,{},pages));
    assert(!sets.california.some(g=>!g.doc.startsWith("CA")));
    assert(!sets.federal.some(g=>g.doc.startsWith("CA")));
    const attempt=(changes,extra=pages)=>TaxPdf.printSets(data,{...docs,...changes},{},extra);
    for(const k of ["1065","CA568","K1-01","CAK1-02",...["B1","B2"].filter(k=>docs[k])])
        assert.throws(()=>attempt({[k]:undefined}));
    assert.throws(()=>attempt({"CAK1-01":docs["CAK1-02"],"CAK1-02":docs["CAK1-01"]}));
    assert.throws(()=>attempt({"K1-99":docs["K1-01"]}));
    assert.throws(()=>attempt({},[...pages,{id:"unknown",year:2025}]));
    if(pages.length) {
        assert.throws(()=>attempt({},[...pages,pages[0]]));
        for(const entry of pages) assert.throws(()=>attempt({},pages.filter(p=>p!==entry)));
        assert.throws(()=>attempt({},pages.map(p=>({...p,year:2024}))));
    }
    if(data.statements.length) {
        const swapped=pages.map(p=>p.id==="StatementA-01"?{...p,memberIndex:1}:p);
        assert.throws(()=>attempt({},swapped));
    }
    const anonymous=attachmentPages(data,null);
    assert(anonymous.every(page=>!page.identified));
    for(const member of person.members) assert(!JSON.stringify(anonymous).includes(member.ssn));
    assert(!JSON.stringify(anonymous).includes(person.company.ein));
    const wrong=structuredClone(docs);
    [wrong["CAK1-01"],wrong["CAK1-02"]]=[wrong["CAK1-02"],wrong["CAK1-01"]];
    assert.throws(()=>memberBundle(data,wrong,person,0),/identity/);
    assert.throws(()=>memberBundle(data,docs,null,0));
    const expected=data.centerChoice==="electronic"?"e-file":data.centerChoice==="paper"?"Ogden, UT":undefined;
    for(const i of data.members.keys()) {
        const fed=docs[memberCopy("K1",i)], ca=docs[memberCopy("CAK1",i)];
        assert.equal(fed.find(row=>row.key==="center")?.value,expected);
        assert(!ca.some(row=>row.key==="center"));
    }
    assert.throws(()=>filingCenter({...data,centerChoice:"accepted"}),/filing method/);
    const alteredCenter=structuredClone(docs["K1-01"]);
    alteredCenter.push({key:"center",name:data.maps.K1.center[0],value:"filed"});
    assert.throws(()=>attempt({"K1-01":alteredCenter}),/item C/);
    assert.throws(()=>memberBundle(data,{...docs,"K1-01":alteredCenter},person,0),/item C/);
    if(data.lines["1065"].K14a!==undefined) {
        const wrongSign=structuredClone(data);
        wrongSign.lines["K1-01"]["14a"]=wrongSign.lines["K1-01"]["1"]-1;
        assert.throws(()=>memberBundle(wrongSign,docs,person,0),/box 14/);
        const wrongGross=structuredClone(data);
        wrongGross.lines["1065"].K14c++;
        assert.throws(()=>memberBundle(wrongGross,docs,person,0),/Schedule K/);
    }
    const wrongGuide=structuredClone(data);
    wrongGuide.lines["CAK1-01"]["19dCA"]=(wrongGuide.lines["CAK1-01"]["19dCA"]||0)+1;
    assert.throws(()=>memberBundle(wrongGuide,docs,person,0),/instructions/);
    const altered=structuredClone(data);
    altered.assembly.memberInstructions.federal.sections[0][0]="unrecognized";
    assert.throws(()=>memberBundle(altered,docs,person,0),/instruction topic/);
    assert.throws(()=>memberBundle(data,docs,person,-1));
    assert.throws(()=>memberBundle(data,docs,person,person.members.length));
    if(data.statements.length) {
        const incomplete=structuredClone(data);
        incomplete.statements.pop();
        assert.throws(()=>memberBundle(incomplete,docs,person,0));
        incomplete.statements=[];
        assert.throws(()=>memberBundle(incomplete,docs,person,0),/Check each box 20 code and statement reference/);
        const missing=structuredClone(docs);
        missing["K1-01"]=missing["K1-01"].filter(e=>e.key!=="statement");
        assert.throws(()=>memberBundle(data,missing,person,0));
    }
    if(pages.length) {
        assert.throws(()=>TaxPdf.bundle(data,{},[pages[0],pages[0]]),/duplicate/);
        assert.throws(()=>TaxPdf.bundle(data,{},[{...pages[0],id:"../secret"}]),/Unexpected/);
        assert.throws(()=>TaxPdf.bundle(data,{},[{...pages[0],details:["Bad\nName"]}]),/Unsupported/);
        assert.throws(()=>TaxPdf.bundle(data,{},[{...pages[0],details:["X".repeat(200)]}]),/too long/);
        const blankDocs=data.lines.CA568.K1c ? reviewed(data,null) : {};
        if(data.lines.CA568.K1c) {
            assert.throws(()=>TaxPdf.bundle(data,{},anonymous));
            assert.throws(()=>TaxPdf.bundle(data,blankDocs,anonymous.filter(item=>item.id!=="CAReceipts-01")));
        }
        await save(".blank",TaxPdf.bundle(data,blankDocs,anonymous));
    }
    if(PartnerNotice.marked(docs)) {
        await save(".notice",TaxPdf.noticePdf(PartnerNotice.page(data,person,0)));
        await save(".notice-blank",TaxPdf.noticePdf(PartnerNotice.page(data,null,0)));
        assert.throws(()=>PartnerNotice.page(data,person,data.members.length),/member/);
    }
    for(const [i] of data.members.entries()) await save(".member-"+i,memberBundle(data,docs,person,i));
};
"""
ROSTER_TEST = r"""
const assert=require("node:assert/strict");
const data=JSON.parse(require("node:fs").readFileSync(0,"utf8"));
data.centerChoice="electronic";
assert.equal(data.members.length,32);
const contact={street:"123 Demo",city:"Fresno",zip:"93701"};
const profile={
  company:{...contact,name:"Studio LLC",ein:"123456780",sos:"202500001234",method:"cash",assets:"42000",
           activity:"Consulting",product:"Design",code:"541600",caCode:"541600",started:"2021-04-07",caStarted:"2022-06-08"},
  members:data.members.map((alias,i)=>({...contact,name:"Member "+alias,role:i?"otherMember":"manager",ssn:String(123450001+i)}))
};
const answers={timing:{date:"2026-03-16",extended:false},33:"yes",eligible:"verified",timely:"verified",elect:"verified",notice:"verified"};
const generate=(source,person,decision)=>prepare(source,person,{reporting:"none"},undefined,decision);
assert(!generate(data,profile,undefined).B2);
assert.throws(()=>generate(data,profile,{...answers,timely:""}),/Schedule B-2/);
const missing=structuredClone(data);
delete missing.lines["CAK1-32"];
assert.throws(()=>generate(missing,profile,answers));
const duplicate=structuredClone(profile);
duplicate.members[31].ssn=profile.members[0].ssn;
assert.throws(()=>generate(data,duplicate,answers),/SSN/);
const redacted=generate(data,null,answers);
assert.equal(redacted.B2.length,35);
assert(!JSON.stringify(redacted).includes("123450001"));
const domestic={route:"domestic",scope:true,cutoff:true,
  partners:data.members.map(member=>({member,request:"none",delivery:"attach"}))};
const full=prepare(data,profile,{reporting:"none"},undefined,answers,undefined,undefined,domestic);
assert(PartnerNotice.marked(full));
assert.equal(PartnerNotice.page(data,profile,31).id,"K3Notice-32");
assert.throws(()=>prepare(data,profile,{reporting:"none"},undefined,answers,undefined,undefined,
  {...domestic,partners:domestic.partners.slice(0,31)}),/roster/);
const docs=generate(data,profile,answers);
assert.equal(docs.B2.length,103);
checkArchives(data,docs,profile).then(()=>{
  console.log(JSON.stringify(Object.fromEntries(Object.entries(docs).map(([k,v])=>[k,xfdf(k,v)]))));
});
"""
TEST = r"""
const assert = require("node:assert/strict");
const data = JSON.parse(require('node:fs').readFileSync(0, "utf8"));
// The standard synthetic case has checked filing separately for each LLC.
if(!data.business && data.owners.length)
    data.entityFilings=Array.from(new Set(data.owners.map(v=>v.split(":")[0])),alias=>({alias,status:"filed"}));
const company={activity:"Consulting",product:"Design",code:"541600",caCode:"541600",method:"cash",
    started:"2021-04-07",caStarted:"2022-06-08",assets:"25000",name:"Test LLC",ein:"123456780",sos:"202500001234",street:"123 Demo",city:"Fresno",zip:"93701"};
if(data.statements.length) Object.assign(company,{activity:"Retail",product:"Household goods",code:"455210",caCode:"455210"});
const person = data.business ? {
  company, members:data.members.map((alias,i)=>({name:"Partner "+(i+1),role:i?"otherMember":"manager",country:"United States",ssn:i?"234567890":"123456789",street:"1 Test",city:"Fresno",zip:"93701"}))
} : {
    payers:data.interestPayers.map((p,i)=>({name:"Example Bank "+(i+1)})),
    rentals:data.properties.map((alias,i)=>({address:(i+1)+" Test St, Fresno, CA 93701",kind:String(i+1)})),
    shares:data.owners.map((alias,i)=>({name:"Example LLC "+(i+1),ein:"12345678"+i})),
    activities:data.rentalQbi?.length ? data.properties.flatMap((alias,i)=>data.rentalQbi[i]?
      [{name:i?"Loft Rentals":"Birch Rentals",taxId:i?"spouse":"primary"}]:[]) :
      Array.from({length:data.linkedQbi ? 0 : data.qualified},(_,i)=>({name:"Example LLC "+(i+1),taxId:"12345678"+i})),
    primary:{first:"Test",middle:"A",last:"O'Neil",occupation:"Writing & Editing",ssn:"123456789",dob:"1985-03-16"},
    spouse:data.joint ? {first:"Other",middle:"",last:"Example",occupation:"Clerk",ssn:"234567890",dob:"1986-08-23"} : null,
    children:["345678901","456789012"].slice(0,data.kids).map((ssn,i)=>({first:"Test",last:"Child",ssn,dob:"201"+(i+2)+"-01-07",relation:"Child"})),
    address:{street:"77 Example <A>",unit:"",city:"Sacramento",zip:"95814"},
    filing:{residence:"same",county:"Sacramento"}
};
if(data.kids) data.childReview=person.children.map((_,i)=>({
    residence:i?"overHalf":"12",student:i?"no":"yes",disabled:i?"yes":"no"
}));
if(data.business && data.lines["1065"]["23"]<0) {
    const review={scope:"current",roles:["other","exception"]};
    const check=(input,rv=review)=>CashMethod.verify({...input,cashReview:rv});
    assert.throws(()=>prepare(data,null,{reporting:"none"}),/section 448/);
    assert.throws(()=>check(data,{...review,scope:"prior"}),/section 448/);
    assert.throws(()=>check(data,{...review,roles:["other"]}),/section 448/);
    assert.throws(()=>check(data,{...review,roles:["passive","other"]}),/classification/);
    const roles=["limited","other"];
    assert.throws(()=>check(data,{...review,roles}),/60% of losses/);
    const sample=(first,second=100-first)=>({...data,lines:{...data.lines,
        "1065":{...data.lines["1065"],23:-1},
        "K1-01":{...data.lines["K1-01"],1:0,J2:first,J3:first},
        "K1-02":{...data.lines["K1-02"],1:-1,J2:second,J3:second}}});
    assert.equal(check(sample(35),{...review,roles}),3500);
    assert.equal(check(sample(34.99,65.01),{...review,roles}),3499);
    assert.throws(()=>check(sample(35.01,64.99),{...review,roles}),/35.01%/);
    assert.throws(()=>check(sample(35,64)),/Reconcile/);
    assert.throws(()=>check(sample(35.001)),/percentages/);
    data.cashReview=review;
}
if(process.argv[3]==="expense-llc25") data.centerChoice="electronic";
if(process.argv[3]==="annual-north25") {
    const policy=data.assembly.partnershipFiling;
    const counts={income:1,information:8,employment:0,excise:0,other:0};
    const assess=(members,changes={})=>PartnershipPaper.assess(policy,members,{...counts,...changes});
    // 26 CFR 301.6011-3(e), examples 3 and 4. Schedules are not separate returns.
    assert.deepEqual(assess(100),{total:9,required:false});
    assert.deepEqual(assess(100,{information:9}),{total:10,required:true});
    assert(assess(101).required);
    assert(assess(2,{employment:1}).required);
    assert(assess(2,{excise:1}).required);
    assert(assess(2,{other:1}).required);
    assert(!PartnershipPaper.assess({...policy,requiredReturns:11},2,{...counts,information:9}).required);
    for(const bad of [{income:-1},{income:0.5},{income:null},{income:"1"},{k1s:2}])
        assert.throws(()=>assess(2,bad),/counts/);
    data.centerChoice="paper";
    assert.throws(()=>filingCenter(data),/office/);
    const evidence={kind:"below",counts,year:2025,members:2,verified:true};
    for(const bad of [{year:2024},{members:3},{verified:false},{kind:"waiver"},{counts:{...counts,information:9}}])
        assert.throws(()=>filingCenter({...data,paperBasis:{...evidence,...bad}}));
    data.paperBasis=evidence;
    assert.equal(filingCenter(data),"Ogden, UT");
    assert.equal(PartnershipFiling.route(data,{},"1065","waiver","").address,undefined);
}
const reporting=data.business ? (data.statements.length?"yes":data.lines.B1?"no":"none") :
    needsDescription(data) ? (data.jobs[0][0]===60000?"no":"yes") : "none";
const reviewed=(input,profile)=>prepare(input,profile,{reporting,other:"Association dues"});
if(data.business || data.properties.length) {
    assert.throws(()=>prepare(data,null));
    assert.throws(()=>prepare(data,null,{reporting:"unsure"}));
    if(needsDescription(data)) {
        assert.throws(()=>prepare(data,null,{reporting:"none"}));
        for(const other of ["", "123456789","<script>", "X".repeat(25)])
            assert.throws(()=>prepare(data,null,{reporting:"yes",other}));
    }
    for(const response of ["none","yes","no"]) {
        const e=prepare(data,null,{reporting:response,other:"Association dues"})[data.business?"1065":"E"];
        assert.deepEqual(e.filter(f=>f.key.includes("1099")).map(f=>f.key),
            response==="none"?["1099no"]:["1099yes","file1099"+response]);
    }
}
if(data.lines["8959"] || data.lines["8960"]) {
    // Private AMT review must retain other taxes, withholding and the
    // Schedule 8812 stop decision. It must not mutate the original packet.
    const snapshot=JSON.stringify(data.lines);
    const amt=MinimumTax.calculate(data,[{price:"5",value:"105",shares:"3000"}],{kind:"none"});
    const lines=amt.data.lines, f=lines["1040"], original=data.lines["1040"];
    assert(amt.us["11"]>0);
    assert.equal(lines.S2["3"],amt.us["11"]);
    for(const key of ["4","11","12","21"]) assert.equal(lines.S2[key],data.lines.S2?.[key]);
    for(const key of ["19","23","25c","25d","33"]) assert.equal(f[key],original[key]);
    assert.equal(f["24"],original["24"]+amt.us["11"]);
    assert.equal((f["37"]||0)-(f["34"]||0),f["24"]-f["33"]);
    if(data.lines["8812"] && !data.lines["8812"]["12"]) assert.deepEqual(lines["8812"],data.lines["8812"]);
    assert.equal(JSON.stringify(data.lines),snapshot);
}
const redacted = reviewed(data,null);
assert(!JSON.stringify(redacted).includes('123456789'));
assert(!JSON.stringify(redacted).includes('Example'));
if(data.lines.B){
    assert(!redacted.B.some(x=>x.key.startsWith("payer") || x.key==="ssn"));
    assert.throws(()=>reviewed(data,{...person,payers:[]}));
    const invalid=structuredClone(person);
    for(const name of ["","<script>","123456789","a".repeat(41)]){
        invalid.payers[0].name=name;
        assert.throws(()=>reviewed(data,invalid));
    }
}
const bad = structuredClone(person);
(data.business ? bad.members[0] : bad.primary).ssn = '000123456';
assert.throws(()=>reviewed(data,bad));
if (data.business) {
    for(const [key,value] of [["method","invalid"],["code","123"],["caCode","X"],["assets","-1"],
        ["started","2021-02-29"],["caStarted","2020-10-14"],["caStarted","2026-02-23"]]) {
        assert.throws(()=>reviewed(data,{...person,company:{...company,[key]:value}}));
    }
    for(const [key,value] of [["code","541611"],["caCode","455219"],["code","445130"],["caCode","456130"]])
        assert.throws(()=>reviewed(data,{...person,company:{...company,[key]:value}}),/activity code/);
    checkActivity(data,{code:"456130",caCode:"445130"});
    const wrongMember=structuredClone(person);
    wrongMember.members[0].role="";
    assert.throws(()=>reviewed(data,wrongMember));
    if(data.lines["1065"].assets!==undefined) {
        assert.throws(()=>reviewed(data,person));
        delete company.assets;
        assert.throws(()=>reviewed(data,{...person,company:{...company,method:"accrual"}}));
        const same=reviewed(data,{...person,company:{...company,assets:String(data.lines["1065"].assets)}});
        assert.equal(same["1065"].filter(f=>f.key==="assets").length,1);
    }
    if(data.lines.B1) {
        const invalid=structuredClone(data);
        invalid.lines.B1.percent0++;
        assert.throws(()=>reviewed(invalid,person));
        const missing=structuredClone(person);
        missing.members[0].country="";
        assert.throws(()=>reviewed(data,missing));
        assert.deepEqual(redacted.B1.map(x=>x.value),data.lines["1065"]["23"]<0?["60","50"]:["60"]);
    }
    const altered=structuredClone(data);
    altered.lines.CA568.B21++;
    assert.throws(()=>otherDeductions(altered));
    if(process.argv[3]==="operating25") {
        const pages=attachmentPages(data,person), files=reviewed(data,person);
        const fed=pages.find(s=>s.id==="1065-21"), ca=pages.find(s=>s.id==="CA568-B21");
        assert.deepEqual(fed.rows.slice(0,-1),ca.rows.slice(3,-1));
        assert.deepEqual(fed.rows.at(-1),["Total other deductions",4500]);
        assert.deepEqual(ca.rows.at(-1),["Total other deductions",10000]);
        for(const costs of [{bank:4500,unknown:1},{bank:4500.1},{}, {...data.operatingCosts,office:499}])
            assert.throws(()=>otherDeductions({...data,operatingCosts:costs},false));
        for(const item of [fed,ca]) {
            const changed=pages.map(p=>p===item?{...p,rows:p.rows.slice(1)}:p);
            assert.throws(()=>TaxPdf.printSets(data,files,{},changed));
            assert.throws(()=>TaxPdf.bundle(data,files,changed));
        }
    }
    if(data.lines.CA568.B21>0) {
        const output=[], classes=new Set();
        const page={replaceChildren:()=>output.splice(0)};
        globalThis.document={getElementById:()=>page,body:{classList:{add:v=>classes.add(v),remove:v=>classes.delete(v)}}};
        let printed=false;
        globalThis.window={print:()=>{
            assert(classes.has("print-statement"));
            assert(output.includes("FEIN 12-3456780 · California SOS 202500001234"));
            assert(output.includes("Total other deductions") && output.at(-1)===String(data.lines.CA568.B21));
            assert(!output.some(v=>String(v).includes("123456789")));
            printed=true;
        }};
        printDeductions(data,company,(_,tag,text)=>output.push(text),String);
        assert(printed && classes.size===0 && output.length===0);
    }
    if(data.statements.length) {
        const cashOnly=data.lines["1065"].assets!==undefined;
        if (cashOnly) {
            const conflict=structuredClone(data);
            conflict.statements[0].Ubia=1;
            assert.throws(()=>reviewed(conflict,person));
        }
        const altered=structuredClone(data);
        altered.statements[0].Ordinary++;
        assert.throws(()=>reviewed(altered,person));
        const output=[], classes=new Set();
        const page={replaceChildren:()=>output.splice(0)};
        globalThis.document={getElementById:()=>page,body:{classList:{add:v=>classes.add(v),remove:v=>classes.delete(v)}}};
        let printed=0;
        for(const [i,m] of person.members.entries()) {
            const other=person.members[1-i];
            const item=data.statements[i];
            globalThis.window={print:()=>{
                assert(classes.has("print-statement"));
                assert(output.includes("Partnership · Test LLC · EIN 12-3456780"));
                assert(output.includes("Partner · "+m.name+" · ID "+m.ssn));
                assert(!output.some(v=>String(v).includes(other.name)||String(v).includes(other.ssn)));
                assert.equal(output[output.indexOf("Ordinary business income (loss)")+1],String(item.Ordinary));
                assert.equal(output[output.indexOf("UBIA of qualified property")+1],cashOnly?"0":i?"6000":"9000");
                assert.equal(output[output.indexOf("W-2 wages")+1],"0");
                printed++;
            }};
            printStatementA(data,person,i,(_,tag,text)=>output.push(text),String);
            assert(classes.size===0 && output.length===0);
        }
        assert.equal(printed,2);
        assert.throws(()=>statementTotals(altered));
        let summary=false;
        globalThis.window={print:()=>{
            assert(output.includes("2025 Form 1065 · Schedule K, line 20c"));
            assert.equal(output[output.indexOf("Ordinary business income (loss)")+1],data.lines["1065"]["23"]<0?"-20000":"20000");
            assert.equal(output[output.indexOf("UBIA of qualified property")+1],cashOnly?"0":"15000");
            assert(!output.some(v=>person.members.some(m=>String(v).includes(m.ssn)||String(v).includes(m.name))));
            summary=true;
        }};
        printStatementA(data,person,null,(_,tag,text)=>output.push(text),String);
        assert(summary && classes.size===0 && output.length===0);
        globalThis.window={print:()=>{throw Error("cancelled")}};
        assert.throws(()=>printStatementA(data,person,0,(_,tag,text)=>output.push(text),String));
        assert(classes.size===0 && output.length===0);
    }
    const duplicate = structuredClone(person);
    duplicate.members[1].ssn = person.members[0].ssn;
    if(["negative-llc25","north25"].includes(process.argv[3])) {
        // A different profit/loss split or absent terms require the actual allocation.
        assert.throws(()=>BusinessActivity.project(data,{mode:"direct",verified:true}));
        const projected=BusinessActivity.project(data,{mode:"entered",values:[18000,12000],verified:true});
        const loss=process.argv[3]==="negative-llc25";
        for(const identity of [person,null]) {
            const forms=reviewed(projected,identity), pages=attachmentPages(projected,identity);
            const first=pages.find(p=>p.id==="ActivityAJ-01");
            assert.deepEqual(first.rows.map(r=>r[1]),loss?[18000,30000,-12000]:[18000,6000,12000]);
            assert.equal(first.identified,!!identity);
            const matches=forms["K1-01"].filter(e=>e.value==="AJ*");
            assert.equal(matches.length,1);
            assert.equal(matches[0].key,loss?"codeAJ":"codeZ");
            assert(!forms["K1-01"].some(e=>e.key==="net704Begin"));
            assert(!forms["CAK1-01"].some(e=>e.key==="net704End"));
            const sets=TaxPdf.printSets(projected,forms,{},pages);
            TaxPdf.printCopy(projected,sets.federal);
            TaxPdf.bundle(projected,forms,pages);
            if(identity) memberBundle(projected,forms,identity,0);
        }
    }
    assert.throws(()=>reviewed(data,duplicate));
}
if (data.properties.length) {
    const wrong = structuredClone(person);
    wrong.rentals[0].kind = "9";
    assert.throws(()=>reviewed(data,wrong));
}
if (data.joint) {
    const duplicate = structuredClone(person);
    duplicate.spouse.ssn = person.primary.ssn;
    assert.throws(()=>reviewed(data,duplicate));
}
if (data.kids) {
    const adult = structuredClone(person);
    adult.children[0].dob = '2006-11-11';
    assert.throws(()=>reviewed(data,adult));
}
let completed=reviewed(data,person);
if(data.lines.CA3801) {
    // The same fit and naming checks apply on state-only activity packets.
    const original=JSON.stringify(data);
    const trial=structuredClone(person);
    const all=[...trial.rentals,...trial.shares];
    for(const bad of ["123456789","12-3456789", "123-45-6789", "Too many letters here", "<script>"]) {
        all[0].shortName=bad;
        assert.throws(()=>reviewed(data,trial),/short activity name/);
    }
    if(all.length>1) {
        all[0].shortName="Demo B";
        all[1].shortName="DEMO-B";
        assert.throws(()=>reviewed(data,trial),/distinct short/);
    }
    all.forEach((x,i)=>x.shortName="Site "+(i+1));
    const withNames=reviewed(data,trial);
    const read=(doc,key)=>withNames[doc].find(x=>x.key===key)?.value;
    for(const [i,item] of all.entries()) assert.equal(read("CA3801","after"+i+"a"),item.shortName);
    for(const form of ["8582","CA3801"]) {
        if(!withNames[form]) continue;
        for(const [i,r] of trial.rentals.entries()) assert.equal(read(form,"IV"+i+"n"),r.shortName);
        let j=0;
        for(const [i,r] of trial.shares.entries()) {
            if(!data.lines.E["P"+"ABCD"[i]+"k"] && !data.lines.E["P"+"ABCD"[i]+"i"]) assert.equal(read(form,"V"+(j++)+"n"),r.shortName);
        }
        for(const part of ["VI","VII","VIII"]) {
            for(let i=0;read(form,part+i+"a")!==undefined;i++) {
                const name=read(form,part+i+"n"), line=read(form,part+i+"s");
                const index="ABCD".indexOf(line.at(-1));
                const row=line.startsWith("Sch E 22")?trial.rentals[index]:trial.shares[index];
                assert.equal(name,row.shortName);
            }
        }
    }
    const again=reviewed(data,null);
    assert.deepEqual(again,redacted);
    assert.equal(JSON.stringify(data),original);
    assert(!JSON.stringify(again).includes("Site "));
    assert(!JSON.stringify(again).includes("Test St"));
}
const allocation={federal:1000,california:500,confirmed:true};
if(data.business) {
    assert.throws(()=>applyToNextYear(data,allocation));
} else {
    const before=JSON.stringify(data.lines);
    const fed=data.lines["1040"]["34"]||0, ca=data.lines.CA540["97"]||0;
    assert.deepEqual(applyToNextYear(data,{federal:0,california:0}),data.lines);
    for(const amount of [-1,0.01,"12",NaN,fed+1])
        assert.throws(()=>applyToNextYear(data,{...allocation,federal:amount,california:0}));
    assert.throws(()=>applyToNextYear(data,{...allocation,federal:0,california:ca+1}));
    if(fed||ca) {
        assert.throws(()=>applyToNextYear(data,{federal:fed,california:ca,confirmed:false}));
        const all=applyToNextYear(data,{federal:fed,california:ca,confirmed:true});
        if(fed) assert.equal(all["1040"]["35a"],0);
        if(ca) assert.equal(all.CA540["99"]+all.CA540["115"],0);
    }
    if(data.prepayments.Federal) {
        completed=prepare(data,person,{reporting,other:"Association dues"},allocation);
    }
    assert.equal(JSON.stringify(data.lines),before);
}
if(checkedBooks(data)) {
    const answers=Object.fromEntries(data.partnershipReview.scheduleB.map(({id})=>[id,"no"]));
    answers["4"]="yes";
    answers.timing={date:"2026-03-16",extended:false};
    answers.authority="verified";
    answers.scope="verified";
    const representative={first:"Sam",last:"Lake",street:"123 Demo",city:"Fresno",zip:"93701",phone:"5595550100"};
    const profile={...person,representative};
    const review=(changes,caseData=data,identity=profile)=>prepare(caseData,identity,{reporting},undefined,{...answers,...changes});
    assert(!completed["1065"].some(f=>f.key.startsWith("scheduleB") || f.key.startsWith("pr_")));
    for(const {id:key} of data.partnershipReview.scheduleB) {
        assert.throws(()=>review({[key]:""}),/Schedule B/);
        if(key!=="4") assert.throws(()=>review({[key]:"yes"}),/Schedule B/);
    }
    assert.throws(()=>review({scope:""}),/Schedule M-3/);
    assert.throws(()=>review({authority:""}),/authorized/);
    assert.throws(()=>review({},data,{...profile,representative:{...representative,phone:"555"}}),/representative/);
    assert.throws(()=>review({},data,{...profile,representative:{...representative,street:"P.O. Box 123"}}),/representative/);
    const redactedB=review({},data,null)["1065"];
    assert(!redactedB.some(f=>f.key.startsWith("pr_")));
    assert(redactedB.some(f=>f.key==="scheduleB4Yes"));
    assert(review({4:"no"})["1065"].some(f=>f.key==="scheduleB4No"));
    for(const [k,n] of [["1a",250000],["assets",1000000]]) {
        const larger=structuredClone(data);
        larger.lines["1065"][k]=n;
        assert(review({},larger)["1065"].some(f=>f.key==="scheduleB4No"));
        larger.lines["1065"][k]--;
        assert(review({},larger)["1065"].some(f=>f.key==="scheduleB4Yes"));
    }
    // Prove that the edition controls both the threshold and question sequence.
    const revised=structuredClone(data);
    const plan=revised.partnershipReview;
    plan.scheduleB.reverse();
    plan.limits.receiptsBelow=revised.lines["1065"]["1a"];
    assert(review({},revised)["1065"].some(f=>f.key==="scheduleB4No"));
    plan.limits.receiptsBelow++;
    assert(review({},revised)["1065"].some(f=>f.key==="scheduleB4Yes"));
    plan.scheduleB.push({id:"99",action:"reviewOnly",prompt:"Synthetic extra question"});
    assert.throws(()=>review({},revised),/question 99/);
    assert.throws(()=>review({99:"yes"},revised),/question 99/);
    assert(review({99:"no"},revised)["1065"].some(f=>f.key==="scheduleB4Yes"));
    plan.year++;
    assert.throws(()=>review({},revised),/Regenerate/);
    const optOut={...answers,timing:{date:"2026-03-16",extended:false},33:"yes",authority:"",timely:"verified",eligible:"verified",elect:"verified",notice:"verified"};
    const opts=(federal=optOut,identity=person,ca=undefined)=>prepare(data,identity,{reporting},undefined,federal,ca);
    for(const key of ["timely","eligible","elect","notice"])
        assert.throws(()=>opts({...optOut,[key]:""}),/Schedule B-2/);
    assert.throws(()=>opts(optOut,profile),/Schedule B-2/);
    assert.throws(()=>opts({...answers,elect:"verified"},profile),/audit decision/);
    const dated=(date,extended)=>opts({...optOut,timing:{date,extended}},null);
    assert.throws(()=>opts({...optOut,timing:undefined},null),/filing date/);
    for(const day of ["2025-12-31","2026-02-29","2026-03-16T00:00:00Z",""])
        assert.throws(()=>dated(day,false),/filing date/);
    assert.throws(()=>dated("2026-03-17","true"),/filing date/);
    assert.throws(()=>dated("2026-03-17",false),/Schedule B-2/);
    assert(dated("2026-09-15",true).B2);
    assert.throws(()=>dated("2026-09-16",true),/Schedule B-2/);
    assert(!PartnershipTiming.assess(data,{date:"2026-10-15",extended:true}).afterCalifornia);
    assert(PartnershipTiming.assess(data,{date:"2026-10-16",extended:true}).afterCalifornia);
    const anonymous=opts(optOut,null);
    assert.equal(anonymous.B2.length,5);
    assert(!JSON.stringify(anonymous).includes("123456789"));
    const caAnswers=Object.fromEntries(data.partnershipReview.form568.map(({id})=>[id,"no"]));
    Object.assign(caAnswers,{scope:"verified",N:data.lines["1065"].M2_6a?"yes":"no",distribution:"verified",R:"yes",EE:"yes",GG1:"yes",KK1:"yes",
        reported:"2024-06-01",remitted:"800.07"});
    const local={...person,dba:"Example Consulting"};
    const caCase=(changes={},applied=0,confirmed=false,p=local)=>
        opts(optOut,p,{answers:{...caAnswers,...changes},applied,confirmed});
    for(const {id:key} of data.partnershipReview.form568) {
        assert.throws(()=>caCase({[key]:""}),/Form 568/);
        if(!["N","R","EE","GG1","KK1"].includes(key)) assert.throws(()=>caCase({[key]:"yes"}),/Form 568/);
    }
    assert.throws(()=>caCase({N:"yes",distribution:""}),/distribution/);
    if(!data.lines["1065"].M2_6a) assert.throws(()=>caCase({N:"yes"}),/cash distribution/);
    assert.throws(()=>caCase({reported:"2024-02-31"}),/remittance/);
    assert.throws(()=>caCase({remitted:"800.7"}),/remittance/);
    assert.throws(()=>caCase({},0,false,person),/DBA/);
    assert.throws(()=>caCase({scope:""}),/California scope/);
    const before=JSON.stringify(data.lines);
    const over=data.lines.CA568["17"];
    for(const n of [over+1,-1,.1,"0"]) assert.throws(()=>caCase({},n,true),/overpayment/);
    if(data.llcPayments) {
        const adjust=changes=>californiaSettlement(data,{applied:0,charges:50,chargesVerified:true,...changes}).CA568;
        assert.throws(()=>adjust({}),/refund and penalties/);
        const credited=adjust({applied:250,confirmed:true});
        assert.equal(credited[21],50);
        assert.equal(credited[19],undefined);
        assert.equal(over,250);
        assert.throws(()=>caCase({},100,false),/confirm/);
        assert(!caCase({},250,true).CA568.some(f=>f.key==="19"));
        completed=caCase({},100,true);
    } else {
        const partners=data.members.map((member,i)=>({member,request:"none",delivery:i?"sent":"attach"}));
        const choice={route:"small",scope:true,cutoff:true,partners};
        const reviewed=(changes,disclosures=answers)=>prepare(data,{...profile,dba:local.dba},
            {reporting},undefined,disclosures,{answers:caAnswers,applied:0},undefined,{...choice,...changes});
        assert(!PartnerNotice.marked(review({})));
        for(const changes of [{scope:false},{cutoff:undefined},{route:"automatic"},{partners:null},
            {partners:partners.slice(1)},{partners:[...partners].reverse()},{partners:[...partners,partners[0]]}])
            assert.throws(()=>reviewed(changes),/Schedule K/);
        const last=changes=>reviewed({partners:[partners[0],{...partners[1],...changes}]});
        assert.throws(()=>last({delivery:""}),/timely notice/);
        assert.throws(()=>last({request:""}),/request/);
        assert.throws(()=>last({request:"early"}),/on or before/);
        assert.throws(()=>last({request:"late"}),/within one month/);
        assert.throws(()=>reviewed({},{...answers,4:"no"}),/question 4/);
        const redacted=route=>prepare(data,null,{reporting},undefined,undefined,undefined,undefined,{...choice,route});
        assert.throws(()=>redacted("small"),/question 4/);
        assert(PartnerNotice.marked(redacted("domestic")));
        if(process.argv[3]==="books25") completed=reviewed({});
        else if(process.argv[3]==="members25") completed=reviewed({route:"domestic"});
        else completed=prepare(data,{...profile,dba:local.dba},{reporting},undefined,answers,{answers:caAnswers,applied:0});
    }
    const family={verified:true,pairs:[[0,1]]};
    const related=(choice=family,AA="yes",p=local)=>prepare(data,p,{reporting},undefined,optOut,
        {answers:{...caAnswers,AA},applied:data.llcPayments?100:0,confirmed:true},choice);
    assert.throws(()=>related({...family,verified:false}),/family roster/);
    assert.throws(()=>related({...family,pairs:[]}),/family roster/);
    assert.throws(()=>related(family,"no"),/question AA/);
    assert.throws(()=>related(family,"yes",{...local,members:[local.members[0],{...local.members[1],country:""}]}),/citizenship/);
    for(const pairs of [[[1,1]],[[1,0],[0,1]],[[1,2]],[[0,-1]],[[0,1.5]]])
        assert.throws(()=>related({verified:true,pairs}),/distinct members/);
    const masked=related(family,"yes",null);
    assert.deepEqual(masked.B1.map(x=>x.value),["100","100"]);
    assert(!JSON.stringify(masked).includes("123456789"));
    const combined=related();
    assert.deepEqual(combined["K1-01"],completed["K1-01"]);
    assert.deepEqual(combined["CAK1-02"],completed["CAK1-02"]);
    assert(combined.CA568.some(x=>x.key==="caAAYes"));
    // A sibling and that sibling's spouse do not imply attribution to the in-law.
    function roster(percentages) {
        const lines={};
        percentages.forEach(([p,l,c],i)=>{
            lines[memberCopy("K1",i)]={J0:p,J1:p,J2:l,J3:l,J4:c,J5:c};
        });
        return {...data,members:percentages.map((_,i)=>"m"+i),lines};
    }
    const chain=roster([[16.66,16.66,10],[33.34,21,24],[20,30,34],[30,32.34,32]]);
    const pairs=[[0,1],[1,2]];
    assert.deepEqual(reportableOwners(chain),[]);
    assert.deepEqual(ownershipReview(chain,{verified:true,pairs}).map(x=>[x.i,x.pct]),[[0,50],[1,70],[2,58]]);
    const below=roster([[16.65,16.65,10],[33.34,21,24],[20,30,34],[30.01,32.35,32]]);
    assert.deepEqual(reportableOwners(below,pairs).map(x=>x.i),[1,2]);
    const eight=roster(Array.from({length:8},()=>[12.5,12.5,12.5]));
    assert.throws(()=>reportableOwners(eight,Array.from({length:8},(_,i)=>Array.from({length:i},(_,j)=>[i,j])).flat()),/seven/);
    if(data.llcPayments) completed=combined;
    assert.equal(JSON.stringify(data.lines),before);
}
const output=Object.entries(completed).map(([name,fields])=>[name,xfdf(name,fields)]);
const first=Object.keys(completed)[0], rows=completed[first];
assert.throws(()=>TaxPdf.fill(data,first,[...rows,rows[0]]),/Duplicate|Conflicting/);
assert.throws(()=>TaxPdf.fill(data,first,[{...rows[0],name:"wrong"}]),/Unexpected/);
const plain=rows.find(e=>!data.maps[template(first)][e.key][1]);
assert.throws(()=>TaxPdf.fill(data,first,[{...plain,value:"W".repeat(3000)}]),/small|length/);
assert.throws(()=>TaxPdf.fill(data,first,[{...plain,value:"bad"+String.fromCharCode(0)}]),/Unsupported/);
checkArchives(data,completed,person).then(()=>{
    console.log(JSON.stringify(Object.fromEntries(output)));
});
"""


def check(ok, reason):
    if not ok:
        raise ValueError(reason)


def unpack(node, prefix=""):
    for field in node.findall(NS + "field"):
        key = prefix + field.attrib["name"]
        value = field.find(NS + "value")
        if value is None:
            yield from unpack(field, key + ".")
        else:
            yield key, value.text


PDFBOX_SHA512 = "768847238f683568507bf73570a2b6fedcbe58b25c7b4f97fba536ba110b290fe96ba065aed58629d41fb94857d76bc1978c2f31d294b553c69f287f71ee9600"


def roundtrip(jar, original, xml, values, form):
    """Optional integration check against the pinned Apache PDFBox 3.0.8 CLI."""
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        src, data, target = root / "orig.pdf", root / "example.xfdf", root / "imported.pdf"
        src.write_bytes(original)
        data.write_text(xml, encoding="utf-8")
        process = subprocess.run(["java", "-Dpdfbox.fontcache=" + temp, "-jar", str(jar),
                                  "import:xfdf", "-i", str(src), "--data", str(data), "-o", str(target)],
                                 capture_output=True, timeout=75)
        check(process.returncode == 0 and target.is_file(), "PDFBox import failed")
        imported = PdfReader(io.BytesIO(target.read_bytes()), strict=True)
        fields = imported.get_fields()
        # For the federal building and member sheets also verify the displayed text
        # widget on the page, independently of the canonical AcroForm value.
        inspect_text = form.startswith(("4562-", "K1-"))
        visible = {ref.idnum: ref.get_object() for page in imported.pages
                   for ref in (page["/Annots"] if "/Annots" in page else [])} if inspect_text else {}
        for key, value in values.items():
            f = fields[key]
            if f.get("/FT") == "/Btn":
                if "/Opt" in f:
                    value = str(f["/Opt"].index(value))
                value = "/" + value
                widgets = [w.get_object() for w in f.get("/Kids", [f.indirect_reference])]
                check(any(w.get("/AS") == value for w in widgets), "appearance " + key)
            elif inspect_text and f.get("/FT") == "/Tx":
                widget = visible.get(f.indirect_reference.idnum)
                check(widget is not None and str(widget.get("/V")) == value, "page widget " + key)
                appearance = widget.get("/AP", {}).get("/N")
                check(appearance and appearance.get_object().get_data(), "text appearance " + key)
            check(str(f.get("/V")) == value, "import " + key)
        return target.read_bytes()


def verify_books(key, pairs, distributed):
    """Independent expected values from the synthetic ledger and two member statements."""
    def field(tag, expected):
        matches = [v for name, v in pairs if name.endswith("." + tag + "[0]") or name == tag]
        check(matches == [str(expected)], f"{key} {tag} expected {expected}, got {matches}")

    total = 6200 if distributed else 200
    cash = 26800 if distributed else 30800
    capital = 26000 if distributed else 30000
    active, passive = (12000, 8000) if distributed else (0, 20000)
    # (Form 1065 page 6, California side 6, value). The two originals have
    # different numbering and distinct fields for the different debt maturities.
    expected = [
        (15,6001,11000), (17,6002,cash), (87,6045,11000), (89,6046,cash),
        (95,6049,400 if distributed else 1000), (97,6050,300 if distributed else 800),
        (111,6057,600 if distributed else 0), (113,6058,500 if distributed else 0),
        (119,6061,10000), (121,6062,capital), (123,6063,11000), (125,6064,cash),
        (126,6065,20000), (133,6073,20000), (140,6080,0), (141,6081,20000),
        (142,6082,10000), (143,6083,2000 if distributed else 0), (145,6085,20000),
        (148,6087,32000 if distributed else 30000), (149,6088,6000 if distributed else 0),
        (154,6091,6000 if distributed else 0), (155,6092,capital)]
    if key == "1065":
        for tag, amount in [("f1_16",cash), ("f5_50",total), ("f6_09",active), ("f6_10",passive)]:
            field(tag, amount)
        for number, _, amount in expected:
            field(f"f6_{number}", amount)
    if key == "CA568":
        for number, amount in [(1019,cash),(5107,total),(5109,total),(5121,20000),(5123,20000),
                               (5125,active),(5126,passive)]:
            field(f"Form 568 - {number}", amount)
        for _, number, amount in expected:
            field(f"Form 568 - {number}", amount)
    first = key.endswith("01")
    deemed = 120 if first else 80
    payment = (3600 if first else 2400) if distributed else 0
    if key.startswith("K1-"):
        field("Line19", ("F" if first else "A") if distributed else "D")
        field("f1_89", payment if distributed else deemed)
        field("f1_30", payment)
        if distributed:
            field("f1_90", "D")
            field("f1_91", deemed)
    if key.startswith("CAK1-"):
        field("Sch K-1 (568) Form - 3075", payment + deemed)
        field("Sch K-1 (568) Form - 3077", payment + deemed)


def reexport(jar, binary, values, fields, doc):
    """Read the offline writer's output through an independent PDF implementation."""
    with tempfile.TemporaryDirectory() as temp:
        source, target = Path(temp) / "filled.pdf", Path(temp) / "saved.xfdf"
        source.write_bytes(binary)
        run = subprocess.run(["java", "-Dpdfbox.fontcache=" + temp, "-jar", str(jar),
                              "export:xfdf", "-i", str(source), "-o", str(target)],
                             capture_output=True, timeout=75)
        check(run.returncode == 0 and target.is_file(), f"{doc} PDFBox export")
        restored = dict(unpack(et.parse(target).find(NS+"fields")))
        for key, expected in values.items():
            if "/Opt" in fields[key]:
                expected = str(fields[key]["/Opt"].index(expected))
            check(restored.get(key) == expected, f"{doc} PDFBox re-export {key}")


def verify_originals(packet, forms, order, pages, transfers, filled, instructions, federal_copy):
    """Compare actual download pairs to public PDFs and independently validated form entries."""
    expected = []
    with zipfile.ZipFile(packet) as z:
        lines = z.read("START.txt").decode("utf-8").splitlines()
        check(instructions in lines, "wrong official instructions")
        check(any(s.startswith("Federal copy required.") for s in lines) == federal_copy, "federal copy routing")
        for index, key in enumerate(order, 1):
            folder = f"{index:03}-{key}"
            stem = folder + "/" + key
            if key not in transfers:
                path = stem + "-review.pdf"
                expected.append(path)
                check(z.read(path) == filled[key], "supporting statement differs " + key)
                check(any(s.startswith(folder + " · Supporting statement") for s in lines), "statement omitted")
                continue
            pdf, xfdf = stem + ".pdf", stem + ".xfdf"
            expected.extend([pdf, xfdf])
            public = forms / (BLANKS[key.split("-")[0]] + ".pdf")
            check(z.read(pdf) == public.read_bytes(), "modified original " + key)
            payload = z.read(xfdf).decode("utf-8")
            check(payload == transfers[key], "wrong transfer " + key)
            root = et.fromstring(payload)
            check(root.find(NS+"f").get("href") == key+".pdf", "cross-folder reference")
            count = len(dict(unpack(root.find(NS+"fields"))))
            used = ", ".join(str(i+1) for k, i, _ in pages if k == key)
            check(f"{folder} · PDF pages {used} · {count} fields" in lines, "transfer index " + key)
        check(z.namelist() == expected + ["START.txt"], "wrong order, duplicate or unexpected data")


def verify_prepared(target, data, federal, california, transfers, filled, pages, jar):
    """The only allowed agency-PDF difference from the inspected fill is its fresh revision ID."""
    destinations = ["LLC", "K1-01", "K1-02"] if data["business"] else ["personal"]
    trailer = rb"/ID \[<[0-9a-fA-F]+> <([0-9a-f]{32})>\] >>\nstartxref\n\d+\n%%EOF\n\Z"
    state = [key for key in california if key not in federal]
    signatures = {"1040": 2, "CA540": 6, "1065": 1, "CA568": 3}
    for dest in destinations:
        single = dest.startswith("K1-")
        expected = []
        with zipfile.ZipFile(str(target) + ".filled-" + dest) as z:
            notes = z.read("START.txt").decode("utf-8")
            check(("Federal copy required." in notes) == ("1040" in california), "wrong federal copy instruction")
            check(("Both spouses" in notes) == bool(data.get("joint")), "wrong signer count")
            check(("applicable waiver" in notes) == (dest == "LLC"), "wrong California route")
            for folder, keys in [("Federal", federal), ("California", state)]:
                if single:
                    keys = [k for k in keys if k.endswith(dest[-3:]) and k.split("-")[0] in
                            {"K1", "CAK1", "StatementA", "ActivityAJ", "ObligationX", "CAReceipts"}]
                    check(keys[0] == (dest if folder == "Federal" else "CA"+dest), "wrong member")
                else:
                    check(f"{keys[0]} on PDF page {signatures[keys[0]]}" in notes, "wrong signature page")
                for index, doc in enumerate(keys, 1):
                    name = f"{index:03}-{doc}.pdf"
                    path = folder + "/" + name
                    expected.append(path)
                    allowed = ", ".join(str(i+1) for _, i, _ in pages([doc]))
                    check(f"{name} · PDF pages {allowed}" in notes.splitlines(), "wrong page selection " + doc)
                    raw = z.read(path)
                    if doc in transfers:
                        original = filled[doc]
                        one, two = re.search(trailer, original), re.search(trailer, raw)
                        check(one and two and one[1] != two[1], "missing incremental PDF " + doc)
                        check(raw[:two.start(1)] + one[1] + raw[two.end(1):] == original, "changed filled PDF " + doc)
                        if jar and not single:
                            # Read the final agency files themselves. The separate
                            # XFDF round trip exercises the blank-form fallback.
                            expected_fields = dict(unpack(et.fromstring(transfers[doc]).find(NS+"fields")))
                            reexport(jar, raw, expected_fields, PdfReader(io.BytesIO(raw), strict=True).get_fields(), doc)
                            print("PDFBox verified saved original", doc, len(expected_fields), flush=True)
                    else:
                        with zipfile.ZipFile(str(target) + ".sheets-" + (dest if single else keys[0])) as sheets:
                            check(sheets.read(folder + "/" + doc + ".pdf") == raw, "wrong identified statement " + doc)
            if "1040" in california:
                for source in [p for p in expected if p.startswith("Federal/")]:
                    copy = source.replace("Federal/", "Federal-Copy/")
                    expected.append(copy)
                    check(z.read(copy) == z.read(source), "wrong federal attachment " + source)
                check("Put Federal-Copy behind California" in notes, "missing assembly instructions")
            if single:
                suffix = dest[-3:]
                expected.extend(f"Member/{doc}{suffix}.pdf" for doc in ("K1Guide", "CAK1Guide"))
                if dest == "K1-01":
                    expected.append("Member/K3Notice-01.pdf")
                check(("Deliver the enclosed" in notes) == (dest == "K1-01"), "wrong K-3 instructions")
            check(z.namelist() == expected + ["START.txt"], "wrong files, order or recipient " + dest)
    print("Checked filled PDFs, page selection and recipients for", ", ".join(destinations), flush=True)


def verify_print_sets(target, sample, data, transfers, filled, render, forms=None, saved_jar=None):
    """Check complete paper order against independent expected sequences.
    Compare artwork and every painted value to the original editable forms.
    """
    from collections import Counter
    if data["business"]:
        federal, california = ["1065"], ["CA568"]
        for i in range(1, len(data["members"])+1):
            federal.append(f"K1-{i:02}")
            if data["statements"]:
                federal.append(f"StatementA-{i:02}")
            if f"ActivityAJ-{i:02}" in filled:
                federal.append(f"ActivityAJ-{i:02}")
            if f"ObligationX-{i:02}" in filled:
                federal.append(f"ObligationX-{i:02}")
            california.append(f"CAK1-{i:02}")
            if f"CAReceipts-{i:02}" in filled:
                california.append(f"CAReceipts-{i:02}")
        federal.extend(k for k in ("B1", "B2") if k in filled)
        if data["lines"]["1065"].get("21"):
            federal.append("1065-21")
        if data["statements"]:
            federal.append("ScheduleK-20c")
        if "ScheduleK-AJ" in filled:
            federal.append("ScheduleK-AJ")
        if data["lines"]["CA568"]["B21"]:
            california.append("CA568-B21")
    else:
        federal = [k for k in ("1040", "S1", "S1A", "S2", "S3", "A", "B", "E", "SE-primary", "SE-spouse", "2441", "6251",
                   "EIC", "8812", "8995", "8959", "8960", "4562-A", "4562-B", "4562-C", "8582") if k in filled]
        california = [k for k in ("CA540", "CAAdj", "CAP", "CA3506", "CA3801") if k in filled]
        if data["stateOnlyScheduleA"]:
            federal.remove("A")
            california.append("A")
        if set(federal) - {"1040", "A", "B"}:
            california.extend(federal)
    check(set(federal + california) == set(filled), "unclassified return attachment")
    originals = {k: PdfReader(io.BytesIO(v), strict=True) for k, v in filled.items()}
    active = {}
    for doc, reader in originals.items():
        if doc not in transfers:
            continue  # A fixed one-page supporting statement, checked separately.
        values = dict(unpack(et.fromstring(transfers[doc]).find(NS+"fields")))
        fields = reader.get_fields()
        for key in values:
            field = fields[key]
            for ref in field.get("/Kids", [field.indirect_reference]):
                widget = ref.get_object()
                view = widget["/AP"]["/N"]
                if field["/FT"] == "/Btn":
                    if widget["/AS"] == "/Off":
                        continue
                    view = view[widget["/AS"]]
                pos = tuple(round(float(v), 3) for v in widget["/Rect"][:2])
                active[doc, ref.idnum] = (*pos, view.get_data())

    def pages(order):
        for key in order:
            for i, page in enumerate(originals[key].pages):
                if key == "B2" and i > int(len(data["members"]) > 15):
                    continue
                if (key in ("EIC", "B1") and i > 0) or (key == "CA3801" and i > 1):
                    continue
                if key == "E" and not (data["owners"] if i else data["properties"]):
                    continue
                yield key, i, page

    if forms is not None and (not data["business"] or sample.startswith("linked-")):
        verify_prepared(target, data, federal, california, transfers, filled, pages, saved_jar)

    for region, order in [("US", federal), ("CA", california)]:
        raw = Path(str(target)+"."+region+".pdf").read_bytes()
        reader = PdfReader(io.BytesIO(raw), strict=True)
        check(set(reader.root_object) == {"/Type", "/Pages", "/ViewerPreferences"} and not reader.is_encrypted,
              "unexpected form, action or attachment in print set")
        expected = list(pages(order))
        if forms is not None:
            verify_originals(str(target)+"."+region+".zip", forms, order, expected, transfers, filled,
                             data["assembly"]["originals"][region], region=="CA" and "1040" in order)
        check(len(reader.pages) == len(expected), f"{sample} {region} page count")
        for out, (key, i, before) in zip(reader.pages, expected):
            reason = f"{sample} {region} {key} page {i+1}"
            check("/Annots" not in out and before.mediabox == out.mediabox, reason+" size or annotations")
            if key not in transfers:
                check(out.get_contents().get_data() == before.get_contents().get_data() and
                      out.extract_text() == before.extract_text(), reason+" wrong statement or member")
                continue
            items = out["/Resources"]["/XObject"]
            check(items["/Base"].get_data() == before.get_contents().get_data(), reason+" original artwork")
            content = out.get_contents().get_data()
            check(content.startswith(b"q /Base Do Q\n"), reason+" background")
            actual = Counter()
            for x, y, name in re.findall(rb"q 1 0 0 1 ([-.0-9]+) ([-.0-9]+) cm (/Entry\d+) Do Q", content):
                actual[float(x), float(y), items[name.decode()].get_data()] += 1
            wanted = Counter(active[key, ref.idnum] for ref in before.get("/Annots", []) if (key, ref.idnum) in active)
            check(actual == wanted and len(items) == sum(wanted.values())+1, reason+" printed fields")
        if render:
            verify_print_artwork(raw, expected, filled, sample+" "+region)
        print(sample, region, len(expected), "assembled pages verified", flush=True)


def verify_print_artwork(raw, expected, filled, label):
    """Exercise the actual static print path as well as the AcroForm renderer."""
    from contextlib import closing
    from itertools import groupby
    import pypdfium2 as pdfium
    from PIL import ImageChops
    # The same K-1 template can be filled dozens of times. Keep only the
    # current source open while comparing its contiguous pages to the packet.
    with pdfium.PdfDocument(raw) as packet:
        for key, group in groupby(enumerate(expected), key=lambda pair: pair[1][0]):
            with pdfium.PdfDocument(filled[key]) as source:
                source.init_forms()
                for n, (_, i, _) in group:
                    with closing(packet[n]) as combined, closing(source[i]) as single:
                        options = dict(scale=1.5, grayscale=True, optimize_mode="print")
                        left = combined.render(**options)
                        right = single.render(**options)
                        try:
                            diff = ImageChops.difference(left.to_pil(), right.to_pil())
                            # PDFium snaps widget rectangles to device pixels. Form
                            # XObjects use fractional positions. Appearance bytes and
                            # page coordinates must still match exactly above.
                            dark = sum(diff.histogram()[80:])
                            check(dark < left.width*left.height*0.012, f"{label} {key} page {i+1} render drift {dark}")
                        finally:
                            left.close()
                            right.close()


def verify_paper_k1(root, forms, data, render):
    """Check the actual browser downloads against both federal member transfers."""
    public = (forms / "f1065sk1.pdf").read_bytes()
    check((root / "paper-blank.pdf").read_bytes() == public, "Modified federal K-1 blank")
    raw = (root / "paper-print.pdf").read_bytes()
    reader = PdfReader(io.BytesIO(raw))
    check(len(reader.pages) == len(data["members"]) == 2 and not reader.get_fields(),
          "Expected two fixed K-1 pages")
    plan = json.loads(base64.b64decode(data["originals"]["K1"]["plan"]))
    keys = {binding[0]: key for key, binding in data["maps"]["K1"].items()}
    for i, page in enumerate(reader.pages, 1):
        values = dict(unpack(et.parse(root / f"paper-{i:02}.xfdf").find(NS+"fields")))
        check(values[data["maps"]["K1"]["center"][0]] == "Ogden, UT", "K-1 paper center")
        entries = [plan["fields"][keys[key]] for key in values]
        widgets = [w for field in entries for w in field["widgets"]]
        objects = page["/Resources"]["/XObject"]
        check(len(objects) == 1 + len(widgets), "Missing K-1 print entries")
        masks = sum(b"/IM true" in obj.get_object().get_data() for name, obj in objects.items() if name != "/Base")
        check(masks == sum(len(f["widgets"]) for f in entries if not f.get("state")), "K-1 font substitution")
        if not render:
            continue
        import pypdfium2 as pdfium
        from PIL import ImageChops
        from contextlib import closing
        with pdfium.PdfDocument(public) as blank, pdfium.PdfDocument(raw) as printed:
            with closing(blank[0]) as before, closing(printed[i-1]) as after:
                opts = dict(scale=3, grayscale=True, optimize_mode="print")
                with closing(before.render(**opts)) as original, closing(after.render(**opts)) as result:
                    ink = ImageChops.subtract(original.to_pil(), result.to_pil())
                    transform = result.get_posconv(after)
                    for widget in widgets:
                        _, x, y = widget["position"]
                        area = transform.to_bitmap(x, y+widget["h"]) + transform.to_bitmap(x+widget["w"], y)
                        check(ink.crop(area).getextrema()[1] >= 96, "Empty K-1 print area")
        print("K-1 test face", i, len(widgets), "visible fields", flush=True)


def verify_printed(original, output, pages, widgets, doc):
    """Check for new ink at every expected field in PDFium's print renderer."""
    import pypdfium2 as pdfium
    from PIL import ImageChops

    with pdfium.PdfDocument(original) as blank, pdfium.PdfDocument(output) as saved:
        blank.init_forms()
        saved.init_forms()
        check(len(blank) == len(saved) == len(pages), doc + " printed page count")
        for number, page in enumerate(pages):
            refs = [ref.idnum for ref in (page["/Annots"] if "/Annots" in page else []) if ref.idnum in widgets]
            if not refs:
                continue
            before, after = blank[number], saved[number]
            options = dict(scale=2, grayscale=True, optimize_mode="print")
            baseline, result = before.render(**options), after.render(**options)
            ink = ImageChops.subtract(baseline.to_pil(), result.to_pil())
            transform = result.get_posconv(after)
            for ref in refs:
                name, (x, y, right, top) = widgets[ref]
                box = transform.to_bitmap(x, top) + transform.to_bitmap(right, y)
                check(ink.crop(box).getextrema()[1] >= 64, f"{doc} page {number+1} blank print area {name}")
            baseline.close()
            result.close()
            before.close()
            after.close()


def verify_filled(original, output, expected, doc, print_check=False):
    """Reopen downloaded files independently of the PDF recipe and the XFDF reader."""
    check(output.startswith(original), doc + " original prefix")
    reader = PdfReader(io.BytesIO(output), strict=True)
    form = reader.root_object["/AcroForm"]
    check(not form.get("/NeedAppearances"), doc + " missing appearances")
    fields = reader.get_fields()
    visible = {ref.idnum: ref.get_object() for page in reader.pages for ref in (page["/Annots"] if "/Annots" in page else [])}
    datasets = None
    if "/XFA" in form:
        packets = form["/XFA"]
        datasets = et.fromstring(packets[packets.index("datasets")+1].get_object().get_data())
    widgets = {}
    for name, text in expected.items():
        field = fields[name]
        ref = field.indirect_reference
        value = text
        button = field["/FT"] == "/Btn"
        if button:
            value = "/" + (str(field["/Opt"].index(text)) if "/Opt" in field else text)
        check(str(field.get("/V")) == value, f"{doc} canonical value {name}")
        marked = 0
        for child in field.get("/Kids", [ref]):
            widget = visible[child.idnum]
            parent = widget["/Parent"] if "/Kids" in field else widget
            check(str(widget.get("/V", parent.get("/V"))) == value, f"{doc} widget {name}")
            if button and widget.get("/AS") == "/Off":
                continue
            widgets[child.idnum] = name, tuple(map(float, widget["/Rect"]))
            normal = widget["/AP"]["/N"]
            if button:
                check(widget["/AS"] == value and b" l S" in normal[value].get_data(), f"{doc} mark {name}")
                marked += 1
            else:
                ink = normal.get_data()
                runs = re.findall(rb"<([0-9a-f]+)> Tj", ink)
                check(bytes.fromhex(b"".join(runs).decode()).decode("latin1") == text.replace("\n", ""),
                      f"{doc} visible value {name}")
        if button:
            check(marked == 1, f"{doc} radio selection {name}")
        if datasets is not None:
            leaf = name.split(".")[-1].split("[")[0]
            if ((doc in ("S1", "S1A", "S2", "S3", "B") and leaf in ("f1_01", "f1_02")) or
                    (doc == "A" and leaf in ("f1_1", "f1_2"))):
                continue  # Explicitly unbound in the IRS template.
            check([node.text for node in datasets.iter(leaf)] == [text], f"{doc} XFA {name}")
    if print_check:
        verify_printed(original, output, reader.pages, widgets, doc)


def statement_text(archive, path, print_check):
    return read_statement(archive.read(path), print_check)


def read_statement(raw, print_check):
    pdf = PdfReader(io.BytesIO(raw), strict=True)
    check(len(pdf.pages) == 1 and not pdf.is_encrypted and not pdf.get_fields(), "unexpected statement structure")
    check(list(pdf.pages[0].mediabox) == [0, 0, 612, 792], "expected letter paper")
    text = pdf.pages[0].extract_text()
    check("TAX YEAR 2025" in text and "1 of 1" in text, "statement scope")
    if print_check:
        import pypdfium2 as pdfium
        with pdfium.PdfDocument(raw) as file:
            page = file[0]
            bitmap = page.render(scale=1.5, optimize_mode="print")
            image = bitmap.to_pil().convert("L")
            check(image.getextrema()[0] < 65, "blank statement")
            w, h = image.size
            for bounds in ((0, 0, w, 42), (0, h-42, w, h), (0, 0, 42, h), (w-42, 0, w, h)):
                check(image.crop(bounds).getextrema()[0] == 255, "statement outside print area")
            bitmap.close()
            page.close()
    return text


def verify_service_payments(sample, key, values):
    # Match the printed form identifiers independently of the edition mappings.
    annual = sample.startswith(("annual-", "allocate"))
    payment = 3000 if sample.endswith("-north25") else 2000
    earned, total = 12000 + payment, 20000 + payment
    fields = {
        "1065": {"f1_30":payment, "f1_45":20000, "f5_06":payment, "f5_08":payment, "f5_29":total,
                 "f6_01":total, "f6_09":earned, "f6_129":payment, "f6_141":total, "f6_145":total,
                 "f6_152":"Guaranteed payments", "f6_153":payment, "f6_154":6000 + payment, "f6_155":26000},
        "K1-01": {"f1_37":payment, "f1_39":payment, "f1_60":earned},
        "K1-02": {"f1_60":8000},
        "E": {"f2_19":15000, "f2_24":14000},
        "SE-primary": {"f1_5":29000 if sample == "allocate25" else 15000},
        "SE-spouse": {"f1_5":14000},
        "8995": {"f1_31":4390},
        "1040": {"f2_03":4390, "f2_35":2959}
    }
    for name, amount in fields.get(key, {}).items():
        check([v for k,v in values.items() if k.endswith(f".{name}[0]")] == [str(amount)], f"{sample} {key} {name}")
    if key == "CA568":
        expected = {4032:payment, 4041:10000-payment, 4043:20000, 5016:payment, 5018:payment,
                    5022:payment, 5024:payment, 5121:total, 5123:total, 5125:earned, 6067:payment,
                    6081:total, 6085:20000, 6091:6000, 6092:26000}
        if annual:
            expected.update({4041:9200-payment, 4042:9200, 4043:20800, 5001:20000, 5002:800, 5003:20800,
                             5105:800, 5106:800, 5122:800, 5123:total+800, 5125:earned+480, 5126:8320,
                             6070:800, 6072:800, 6073:total+800, 6081:total+800})
        for number, amount in expected.items():
            check(values[f"Form 568 - {number}"] == str(amount), f"{sample} CA568 {number}")
    if key.startswith("CAK1-"):
        if annual:
            share, profit = (480, 12000) if key.endswith("01") else (320, 8000)
            for number, amount in {2012:profit, 2013:share, 2014:profit+share, 3072:share, 3073:share}.items():
                check(values[f"Sch K-1 (568) Form - {number}"] == str(amount), f"{sample} {key} {number}")
        for number in (2024, 2026, 2032, 2034):
            expected = str(payment) if key.endswith("01") else "0"
            check(values.get(f"Sch K-1 (568) Form - {number}", "0") == expected, f"{sample} {key} {number}")
    if key == "K1-02":
        check(not any(k.endswith((".f1_37[0]", ".f1_39[0]")) and v != "0" for k,v in values.items()),
              "service payment assigned to second member")


    if annual and key == "CAAdj":
        for number, amount in {1062:54000, 1064:960, 3009:960, 4032:171951, 4034:960}.items():
            check(values[f"540ca_form - {number}"] == str(amount), f"{sample} {key} {number}")
    if annual and key == "CA540":
        for number, amount in {2019:171951, 2022:960, 2023:172911, 2025:161499, 2030:7897, 5006:4841}.items():
            check(values[f"540_form_{number}"] == str(amount), f"{sample} {key} {number}")


def check_member_guides(archive, i, data, print_check, receipts=False, activity=False, obligation=False, member_obligation=False, prepared=False):
    suffix = f"-{i+1:02}"
    fed, ca = (data["lines"][doc + suffix] for doc in ("K1", "CAK1"))
    paths = ([f"Member/K1Guide{suffix}.pdf", f"Member/CAK1Guide{suffix}.pdf"] if prepared else
             [f"Federal/K1Guide{suffix}-review.pdf", f"California/CAK1Guide{suffix}-review.pdf"])
    for path, source, topics in (
        (paths[0], "https://www.irs.gov/pub/irs-prior/i1065sk1--2025.pdf", {
            "Box 1 ": True, "Schedule E, Part II": True, "Boxes 4a": bool(fed.get("4a")),
            "Box 14 ": "14c" in fed, "Code A": "19A" in fed, "Code F": "19F" in fed,
            "Code D": "19D" in fed, "Code Z": bool(data["statements"]), "Box 20 · Code AJ": activity, "Form 461": activity,
            "Item K3 and box 20": obligation}),
        (paths[1], "https://www.ftb.ca.gov/forms/2025/2025-568-k-1-instructions.html", {
            "Full-year California": True, "FTB 3801": True, "Lines 4a": bool(ca.get("4ad")),
            "Line 18c": "1c" in ca, "Line 19a": bool(ca.get("19dCA")), "Line 20c": receipts, "Item D · Payment obligations": member_obligation})
    ):
        text = " ".join(statement_text(archive, path, print_check).split())
        check(source in text and "Keep this guide out of the returns." in text, "member instructions source")
        check(("Private review copy." in text) != prepared, "wrong member guide status")
        check("Test LLC" not in text and not re.search(r"Partner \d|\d{5}|\d{2}-\d{7}", text),
              "unexpected private information on member instructions")
        for name, required in topics.items():
            check(((name if not name.startswith("Code ") else ("20 · " if name=="Code Z" else "19 · ")+name) in text) == required,
                  f"{path} wrong topic {name}")
    return paths


def check_archive(target, data, filled, print_check, notices):
    qbi = data["statements"]
    attachments = set()
    ca = "California/CA568-B21-review.pdf"
    other = data["lines"]["CA568"]["B21"]
    summary = "Federal/ScheduleK-20c-review.pdf"
    fed_cost = "Federal/1065-21-review.pdf"
    annual = data["lines"]["CA568"].get("K1c")
    if annual:
        attachments.update(f"California/CAReceipts-{i+1:02}-review.pdf" for i in range(len(data["members"])))
    if data["lines"]["1065"].get("21"):
        attachments.add(fed_cost)
    if other:
        attachments.add(ca)
    if qbi:
        attachments.add(summary)
        attachments.update(f"Federal/StatementA-{i+1:02}-review.pdf" for i in range(len(qbi)))
    with zipfile.ZipFile(target) as archive:
        check(len(archive.namelist()) == len(filled) + len(attachments), "unexpected files in partnership return")
        for path in attachments:
            text = statement_text(archive, path, print_check)
            check("12-3456780" in text and "Private review copy" in text, "missing partnership ID")
            if path in (fed_cost, ca) and fed_cost in attachments:
                required = [("Advertising", 100), ("Bank fees", 200), ("Insurance", 300),
                            ("Legal and accounting", 400), ("Office expenses", 500), ("Professional fees", 600),
                            ("Software", 700), ("Travel", 800), ("Utilities", 900)]
                extra = [("Repairs and maintenance", 1000), ("Rent", 2000), ("Taxes and licenses", 2500)]
                if path == ca:
                    check("Form 568" in text and "California SOS 202500001234" in text, "California statement")
                    required = extra + required
                else:
                    check("Form 1065" in text and "California SOS" not in text and
                          not any(label in text for label, _ in extra), "federal statement")
                total = sum(amount for label, amount in required)
                for label, amount in required + [("Total other deductions", total)]:
                    check(len(re.findall(re.escape(label) + r"\s*" + re.escape(f"{amount:,}") + r"(?![\d,])",
                                         text)) == 1, "expense row " + label)
            elif path.startswith("California/CAReceipts-"):
                amount = 480 if path.endswith("-01-review.pdf") else 320
                check("Annual LLC tax" in text and "Line 18c" in text and f"{amount}.00" in text, "annual tax statement")
            elif path == ca:
                if annual:
                    remaining = data["lines"]["1065"]["14"] - annual
                    if remaining:
                        check(re.search(r"Taxes and licenses\s*" + f"{remaining:,}" + r"(?![\d,])", text),
                              "California deductible taxes")
                    else:
                        check("Taxes and licenses" not in text, "the annual tax cannot remain in state deductions")
                check("Form 568" in text and "California SOS 202500001234" in text and
                      "Total other deductions" in text and f"{other:,}" in text and "Rent" in text, "state expenses")
            else:
                check("Form 1065" in text and "W-2 wages" in text and "UBIA of qualified property" in text, "QBI rows")
                row = None if path == summary else int(path.split("-")[1])-1
                for key, label in [("Ordinary", "Ordinary business income (loss)"), ("Wages", "W-2 wages"),
                                   ("Ubia", "UBIA of qualified property")]:
                    value = sum(item[key] for item in qbi) if row is None else qbi[row][key]
                    check(re.search(re.escape(label) + r"\s*" + re.escape(f"{value:,}") + r"(?![\d,])", text), key)
            for i in range(len(data["members"])):
                ssn = str(123450001+i) if len(data["members"]) == 32 else ("234567890" if i else "123456789")
                annual_page = path == f"California/CAReceipts-{i+1:02}-review.pdf"
                belongs = annual_page or path == f"Federal/StatementA-{i+1:02}-review.pdf"
                check((ssn in text) == belongs, "unexpected partner on attachment")
                if belongs:
                    check(f"Partner {i+1} " in text and ("Line 18c" if annual_page else "Statement A") in text, "statement attached to wrong name")
        for i in range(len(data["members"])):
            fed, state = f"K1-{i+1:02}", f"CAK1-{i+1:02}"
            paths = [f"Federal/{fed}-review.pdf", f"California/{state}-review.pdf"]
            if annual:
                paths.append(f"California/CAReceipts-{i+1:02}-review.pdf")
            if qbi:
                paths.append(f"Federal/StatementA-{i+1:02}-review.pdf")
            with zipfile.ZipFile(str(target) + f".member-{i}") as private:
                notice = f"Federal/K3Notice-{i+1:02}-review.pdf"
                guides = check_member_guides(private, i, data, print_check)
                check(sorted(private.namelist()) == sorted(paths + guides + ([notice] if notices else [])), "unexpected member file")
                if notices:
                    text = statement_text(private, notice, print_check)
                    check("Test LLC" in text and f"Partner {i+1}" in text and f"Partner {2-i}" not in text and
                          "2025 Schedule K-3" in text and "only if you request" in text and
                          not re.search(r"\d{2,3}-?\d{2}-?\d{4,5}", text), "notice identity or wording")
                    if i == 0:
                        check(private.read(notice) == Path(str(target) + ".notice").read_bytes(), "standalone notice")
                        blank = PdfReader(str(target) + ".notice-blank", strict=True).pages[0].extract_text()
                        check("Test LLC" not in blank and "Partner 1" not in blank and "____" in blank, "blank notice")
                for path in paths:
                    copy, original = private.read(path), archive.read(path)
                    if "StatementA" not in path and "CAReceipts" not in path:
                        # Each incremental PDF save includes a new random second file identifier.
                        # Compare every other byte, including the original ID and the entire XFA packet.
                        trailer = rb"/ID \[<[0-9a-fA-F]+> <([0-9a-f]{32})>\] >>\nstartxref\n\d+\n%%EOF\n\Z"
                        one, two = re.search(trailer, copy), re.search(trailer, original)
                        check(one and two and one.span(1) == two.span(1) and one[1] != two[1], "member PDF revision IDs")
                        copy = copy[:one.start(1)] + two[1] + copy[one.end(1):]
                    check(copy == original, "different bound K-1 or statement")
    if attachments:
        with zipfile.ZipFile(str(target) + ".blank") as blank:
            expected = attachments | ({("California/" if k.startswith("CA") else "Federal/") + k + "-review.pdf"
                                       for k in filled} if annual else set())
            check(sorted(blank.namelist()) == sorted(expected), "missing identity-free statements")
            for path in attachments:
                text = statement_text(blank, path, False)
                check("Incomplete review copy" in text and not re.search(r"\d{9}|12-3456780|Test LLC|Studio LLC", text),
                      "identity in blank statement")
    with zipfile.ZipFile(target) as archive:
        return {Path(p).name.removesuffix("-review.pdf"): archive.read(p) for p in attachments}


def private_household(target, forms, sample, data, print_check):
    transfers = json.loads(Path(str(target) + ".json").read_text(encoding="utf-8"))
    filled = {}
    sources = {**BLANKS, "2441": "f2441", "CA3506": "ca3506", "CAP": "ca540-p"}
    with zipfile.ZipFile(target) as archive:
        check(len(archive.namelist()) == len(transfers), "Unexpected care attachment")
        for key, xml in transfers.items():
            folder = "California" if key.startswith("CA") else "Federal"
            filled[key] = archive.read(folder + "/" + key + "-review.pdf")
            if key in {"2441", "CA3506", "CAP", "1040", "CA540", "8812", "S3"}:
                original = (forms / (sources[key] + ".pdf")).read_bytes()
                values = dict(unpack(et.fromstring(xml).find(NS+"fields")))
                verify_filled(original, filled[key], values, key, print_check)
    verify_print_sets(target, sample, data, transfers, filled, print_check)
    return filled


def verify_supporting_sheets(packet, archive, ids, render):
    """Verify the separate entity and recipient copies against the reviewed PDFs."""
    federal = ["Federal/ScheduleK-20c.pdf", "Federal/ScheduleK-AJ.pdf"]
    california = ["California/CA568-B21.pdf"]
    recipients = {}
    for suffix in ("01", "02"):
        us = [f"Federal/{kind}-{suffix}.pdf" for kind in ("StatementA", "ActivityAJ", "ObligationX")]
        ca = [f"California/CAReceipts-{suffix}.pdf"]
        federal.extend(us)
        california.extend(ca)
        recipients["K1-" + suffix] = us + ca
    originals = {}
    for destination, paths in {"1065": federal, "CA568": california, **recipients}.items():
        with zipfile.ZipFile(str(packet) + ".sheets-" + destination) as sheets:
            check(sorted(sheets.namelist()) == sorted(paths), "unexpected supporting sheets for " + destination)
            for path in paths:
                page = " ".join(statement_text(sheets, path, render).split())
                form = "1065" if path.startswith("Federal/") else "568"
                footer = f"Supporting statement · Form {form} · 2025"
                check(footer in page and "Private review copy" not in page, "incorrect supporting footer")
                if destination in recipients:
                    member = int(destination[-1]) - 1
                    check(ids[member] in page and ids[1-member] not in page, "wrong supporting recipient")
                    check(sheets.read(path) == originals[path], "member statements differ from LLC statements")
                else:
                    originals[path] = sheets.read(path)
                    review = statement_text(archive, path[:-4] + "-review.pdf", False)
                    before, label, _ = " ".join(review.split()).partition("Private review copy.")
                    check(label and before.strip() == page.partition(footer)[0].strip(), "changed statement " + path)
    print("19 supporting sheets matched across two returns and two private member packets", flush=True)


def verify_delivery(packet, data, render, entity, allocated):
    names = ["Test A O'Neil" if entity == 0 or allocated else "Other Example", "Other Partner"]
    company = "Example LLC " + str(entity+1)

    def check_recipient(text, i):
        check(names[i] in text and names[1-i] not in text and company in text, "notice for wrong member")
        check("Partner notice." in text and "review copy" not in text.lower(), "wrong notice status")
        check(not re.search(r"\d{5}|\d{3}-\d{2}-\d{4}|@|Fresno|Sacramento", text), "private notice details")

    for i in (0, 1):
        election = read_statement(Path(str(packet)+f".election-{i}").read_bytes(), render)
        check_recipient(election, i)
        check("elected out" in election and "6221(b)" in election, "missing election wording")
        with zipfile.ZipFile(str(packet)+f".filled-K1-{i+1:02}") as member:
            check_member_guides(member, i, data, render, receipts=True, activity=True,
                                obligation=True, member_obligation=i == 0, prepared=True)
            if i == 0:
                notice = statement_text(member, "Member/K3Notice-01.pdf", render)
                check_recipient(notice, i)
                check("2025 Schedule K-3" in notice and "only if you request" in notice, "notice content")
            else:
                check(not any("K3Notice" in name for name in member.namelist()), "duplicate notice")


def verify_member_filing(target, render):
    """Read the actual numbered PDFs, including the copy assembled behind Form 540."""
    with zipfile.ZipFile(str(target)+".unfiled") as archive, zipfile.ZipFile(str(target)+".filled-personal") as standard:
        added = set(archive.namelist()) - set(standard.namelist())
        check(len(added) == 1 and set(standard.namelist()).issubset(archive.namelist()), "one extra statement")
        statement = added.pop()
        check(re.fullmatch(r"California/\d{3}-CA540-568-02.pdf", statement), "wrong statement destination")
        order = archive.namelist()
        check(order[order.index(statement)+1] == "Federal-Copy/001-1040.pdf", "statement assembly")
        instructions = archive.read("START.txt").decode("utf8")
        check(statement.split("/")[1] in instructions and "Attach each unfiled LLC statement" in instructions,
              "missing member instructions")
        text = read_statement(archive.read(statement), render)
        for expected in ("INDIVIDUAL", "Form 540", "Unfiled LLC return", "123-45-6789", "Test A O'Neil",
                         "Other Example", "Example LLC 2", "12-3456781", "has not filed its 2025 California Form 568."):
            check(expected in text, "missing statement field " + expected)
        for private in ("Example LLC 1", "12-3456780", "234-56-7890", "345-67-8901", "Private review"):
            check(private not in text, "unrelated data on statement")
        for name in order:
            if name.startswith("Federal/"):
                check(archive.read(name) == archive.read(name.replace("Federal/", "Federal-Copy/")), "federal copy changed")
    def book(suffix):
        return PdfReader(str(target)+suffix, strict=True).pages

    standard_ca, federal, with_statement = book(".CA.pdf"), book(".US.pdf"), book(".unfiled.pdf")
    insert = len(standard_ca) - len(federal)
    check(insert > 0 and len(with_statement) == len(standard_ca) + 1, "statement page count")
    for i, page in enumerate(with_statement):
        if i == insert:
            check("Example LLC 2" in page.extract_text() and "Private review" in page.extract_text(),
                  "statement missing from print review")
        else:
            original = standard_ca[i if i < insert else i - 1]
            check(page.get_contents().get_data() == original.get_contents().get_data(), "other print page changed")
    with zipfile.ZipFile(str(target)+".unfiled-originals") as archive:
        check(sum(name.endswith("/CA540-568-02.pdf") for name in archive.namelist()) == 1, "missing paired attachment")


def verify_linked_returns(target, forms, render, allocated=False, jar=None, saved_jar=None):
    """Reopen both matching LLC exports, including all four private supplements."""
    for entity, alias in enumerate(("north", "south")):
        data = json.loads(Path(str(target) + "." + alias).read_text(encoding="utf-8"))
        packet = Path(str(target) + ".linked-" + alias)
        transfers = json.loads(Path(str(packet) + ".json").read_text(encoding="utf-8"))
        with zipfile.ZipFile(packet) as archive:
            filled = {Path(p).name.removesuffix("-review.pdf"): archive.read(p) for p in archive.namelist()}
            for key, xml in transfers.items():
                form = key.split("-")[0]
                original = (forms / (BLANKS[form] + ".pdf")).read_bytes()
                expected = dict(unpack(et.fromstring(xml).find(NS + "fields")))
                verify_filled(original, filled[key], expected, key, render)
                if jar:
                    imported = roundtrip(jar, original, xml, expected, key)
                    reexport(jar, imported, expected, PdfReader(io.BytesIO(original)).get_fields(), key)
            summary = statement_text(archive, "Federal/ScheduleK-AJ-review.pdf", render)
            for phrase in ("Code AJ", "Schedule K, line 20c", "30,000", "10,000", "20,000"):
                check(phrase in summary, "business activity totals " + phrase)
            ids = [("123456789", "234567890")[0 if allocated else entity], "56789012" + str(entity)]
            verify_supporting_sheets(packet, archive, ids, render)
            verify_delivery(packet, data, render, entity, allocated)
            for i, (tax, receipts) in enumerate([("480.00", "18,000.00"), ("320.00", "12,000.00")]):
                suffix = f"-{i+1:02}"
                path = "California/CAReceipts" + suffix + "-review.pdf"
                text = statement_text(archive, path, render)
                for phrase in [tax, receipts, ids[i], "Line 18c", "20c", "Example LLC " + str(entity+1)]:
                    check(phrase in text, "missing linked member information " + phrase)
                check(ids[1-i] not in text, "another member in the linked supplement")
                activity = "Federal/ActivityAJ" + suffix + "-review.pdf"
                text = statement_text(archive, activity, render)
                for phrase in ("Code AJ", ids[i], "Example LLC " + str(entity + 1),
                               ("18,000", "12,000")[i], ("6,000", "4,000")[i], ("12,000", "8,000")[i]):
                    check(phrase in text, "missing AJ amount or identity " + phrase)
                check(ids[1-i] not in text, "another member in AJ statement")
                with zipfile.ZipFile(str(packet) + ".member-" + str(i)) as single:
                    check(single.read(path) == archive.read(path), "wrong combined supplement")
                    check(single.read(activity) == archive.read(activity), "wrong AJ statement")
                    obligation = "Federal/ObligationX" + suffix + "-review.pdf"
                    payment = statement_text(single, obligation, render)
                    for phrase in ("Code X", "Item K3", ids[i], "Note A", "Note B",
                                   "Related person" if i else "Member", "320" if i else "480"):
                        check(phrase in payment, "payment obligation " + phrase)
                    check(ids[1-i] not in payment and archive.read(obligation) == single.read(obligation),
                          "wrong obligation disclosure")
                    for private in (alias+"@example.org", "559555010"+str(entity+1)):
                        check(all(private.encode().hex().encode() not in single.read(k) and
                                  private.encode() not in single.read(k) for k in single.namelist()), "private signer in K-1")
                    check_member_guides(single, i, data, render, receipts=True, activity=True,
                                        obligation=True, member_obligation=i==0)
                    check("Federal/ScheduleK-AJ-review.pdf" not in single.namelist(), "entity totals in member ZIP")
                    check(not any(f"-{2-i:02}-review.pdf" in name for name in single.namelist()),
                          "another member in a private copy")
        verify_print_sets(packet, "linked-" + alias, data, transfers, filled, render, forms, saved_jar)
    print("Two LLCs, four private member supplements and the joint return reconciled", flush=True)


def verify_member_receipts(target, forms, sample, data, print_check):
    if sample != "books25":
        return
    target = Path(str(target) + ".receipts")
    transfers = json.loads(Path(str(target) + ".json").read_text(encoding="utf-8"))
    original = (forms / "ca568-k-1.pdf").read_bytes()
    original_fields = PdfReader(io.BytesIO(original), strict=True).get_fields()
    with zipfile.ZipFile(target) as archive:
        filled = {Path(p).name.removesuffix("-review.pdf"): archive.read(p) for p in archive.namelist()}
        for i, (amount, identity) in enumerate([("18,000.00", "123456789"), ("12,000.00", "234567890")]):
            suffix = f"-{i+1:02}"
            doc = "CAK1" + suffix
            values = dict(unpack(et.fromstring(transfers[doc]).find(NS+"fields")))
            verify_filled(original, filled[doc], values, doc, print_check)
            fields = PdfReader(io.BytesIO(filled[doc]), strict=True).get_fields()
            markers = {"Sch K-1 (568) Form - " + str(n) for n in (3089, 3090)}
            for name in markers:
                check(values[name] == "See attached", "missing supplemental reference")
            for name, field in original_fields.items():
                before = field.indirect_reference.get_object()
                after = fields[name].indirect_reference.get_object()
                check(("/AA" in after) == ("/AA" in before and name not in markers), "unexpected action change " + name)
            path = "California/CAReceipts" + suffix + "-review.pdf"
            text = statement_text(archive, path, print_check)
            for phrase in ("Line 20c", "Test LLC", f"Partner {i+1}", identity, amount, "EZ, LAMBRA, MEA, TTA"):
                check(phrase in text, "missing supplemental detail " + phrase)
            check(len(re.findall(r"(?<![\d,])0\.00\b", text)) == 2, "zone statement amounts")
            with zipfile.ZipFile(str(target) + ".member-" + str(i)) as single:
                guides = check_member_guides(single, i, data, print_check, receipts=True)
                check(set(single.namelist()) == {*guides, path, "California/" + doc + "-review.pdf",
                      "Federal/K1" + suffix + "-review.pdf", "Federal/StatementA" + suffix + "-review.pdf"},
                      "unexpected California member archive")
                check(single.read(path) == archive.read(path), "incorrect member statement")
                check(("123456789" if i else "234567890") not in text and
                      ("18,000.00" if i else "12,000.00") not in text, "other member disclosure")
    verify_print_sets(target, sample + "-receipts", data, transfers, filled, print_check)


def verify_payroll_forms(target, forms, sample, data, print_check):
    if sample not in ("payroll-credit25", "payroll-extension25", "payroll-household25"):
        return
    filled = private_household(Path(str(target) + ".social"), forms, sample + "-credit", data, print_check)
    extension = 100 if sample == "payroll-extension25" else 0
    activity = sample == "payroll-household25"
    expected = {
        "S3": {"f1_27": extension or None, "f1_28": 862, "f1_37": 862 + extension},
        "1040": {"f2_20": 24300, "f2_27": 862 + extension, "f2_28": 862 + extension,
                 "f2_29": 25162 + extension, "f2_31": None if activity else 464 + extension,
                 "f2_35": 6469 if activity else None},
        "CA540": {"540_form_5006": 4966 if activity else 1380}
    }
    for key, entries in expected.items():
        fields = PdfReader(io.BytesIO(filled[key])).get_fields()
        for name, value in entries.items():
            item, = [field for label, field in fields.items() if label == name or label.endswith(f".{name}[0]")]
            check(str(item.get("/V") or "") == ("" if value is None else str(value)), f"{sample} {key} {name}")
    print(sample, "Social Security credit, extension and settlement verified")


def verify_residence(target, forms, data, print_check):
    filled = private_household(Path(str(target) + ".residence"), forms, "care25-renter", data, print_check)
    for key, expected in {
        "1040": {"f1_15[0]": "O'Neil JR", "c1_6[0]": "/1", "f2_44[0]": "5595550123",
                 "f2_45[0]": "test@example.org", "f2_31[0]": 4854},
        "CA540": {"540_form_1006": "JR", "540_form_1027": "Prior", "540_form_1028": "Fresno",
                  "540_form_1030": "44 Test St", "540_form_1031": "A", "540_form_1032": "Fresno",
                  "540_form_1033": "CA", "540_form_1034": "93701", "540_form_2037": 340,
                  "540_form_3004": 120, "540_form_3005": 460, "540_form_3006": 156,
                  "540_form_5007": 1644, "540_form_6002": "test@example.org", "540_form_6003": "5595550123"},
        "CAP": {"540P-3029": 276, "540P-3039": 120, "540P-3040": 120, "540P-3041": 156},
    }.items():
        pdf = PdfReader(io.BytesIO(filled[key]), strict=True)
        fields = {k.split(".")[-1]: v.get("/V", "") for k, v in pdf.get_fields().items()}
        for name, value in expected.items():
            check(fields[name] == str(value), f"Residence transfer {key} {name}")
        if key == "CA540":
            check(fields["540_form_1029 CB"] in ("", "/Off"), "incorrect same address")
        if key == "1040":
            check(fields["c1_7[0]"] in ("", "/Off"), "spouse election changed")
    print("Combined residence, renter and child care fields verified")


def verify_care(target, forms, sample, data, print_check):
    if sample not in ("care25", "care-low25", "improvements25", "ocr-improvements25"):
        return
    filled = private_household(Path(str(target) + ".care"), forms, sample + "-care", data, print_check)
    if sample == "care25":
        for key, expected in {
            "2441": {"f1_5[0]": "12-3456781", "f1_18[0]": 6000, "f1_27[0]": 5000, "f1_32[0]": 20,
                     "f1_37[0]": 1000, "f2_14[0]": 1000, "f2_20[0]": 5000},
            "S3": {"f1_04[0]": 1000, "f1_25[0]": 1000},
            "1040": {"f2_12[0]": 1000, "f2_31[0]": 4854},
            "CA3506": {"3506 - 1001": "123456789", "3506 - 1018": "123456781", "3506 - 1034": 6000,
                       "3506 - 1053": 20, "3506 - 1055": 34, "3506 - 1058": 340, "3506 - 2021": 5000},
            "CAP": {"540P-2012": 616, "540P-2016": 340, "540P-2017": 340, "540P-2018": 276},
            "CA540": {"540_form_2037": 340, "540_form_5007": 1524},
        }.items():
            pdf = PdfReader(io.BytesIO(filled[key]), strict=True)
            fields = {k.split(".")[-1]: v.get("/V", "") for k, v in pdf.get_fields().items()}
            for name, value in expected.items():
                check(fields[name] == str(value), f"Dependent care transfer {key} {name}")
    if sample == "care25":
        verify_residence(target, forms, data, print_check)
    print(sample, "private care credit and settlement verified")


def verify_minimum_tax(target, forms, sample, data, print_check):
    if sample not in ("single25", "family25", "bank25", "improvements25", "annual-household25"):
        return
    target = Path(str(target) + ".amt")
    transfers = json.loads(Path(str(target) + ".json").read_text(encoding="utf-8"))
    filled = {}
    sources = {**BLANKS, "6251": "f6251", "CAP": "ca540-p"}
    with zipfile.ZipFile(target) as archive:
        check(len(archive.namelist()) == len(transfers), "Unexpected minimum tax attachment")
        for key, xml in transfers.items():
            folder = "California" if key.startswith("CA") else "Federal"
            filled[key] = archive.read(folder + "/" + key + "-review.pdf")
            if key in {"6251", "CAP", "1040", "CA540", "8812", "S2"}:
                original = (forms / (sources[key] + ".pdf")).read_bytes()
                values = dict(unpack(et.fromstring(xml).find(NS+"fields")))
                verify_filled(original, filled[key], values, key, print_check)
    # Pin the observed agency field names independently of the mapping,
    # XFDF export and print writer. Swapping two valid widgets must fail.
    if sample == "bank25":
        for key, expected in {
            "6251": {"f1_13[0]": 100000, "f1_26[0]": 162000, "f1_27[0]": 137000, "f1_29[0]": 6500,
                     "f1_32[0]": 3186, "f1_33[0]": 3314},
            "S2": {"f1_12[0]": 3314, "f1_13[0]": 3314},
            "8812": {"f1_18[0]": 6500, "f1_19[0]": 4400, "f2_2[0]": "", "f2_16[0]": ""},
            "1040": {"f2_09[0]": 3314, "f2_10[0]": 6500, "f2_16[0]": 2100, "f2_24[0]": 0,
                     "f2_29[0]": 6707, "f2_31[0]": 4607, "f2_35[0]": ""},
            "CAP": {"540P-1012": 100000, "540P-2004": 162000, "540P-2005": 123667, "540P-2007": 2683,
                    "540P-2008": 790, "540P-2009": 1893},
            "CA540": {"540_form_3007": 1893, "540_form_3010": 1893, "540_form_3027": "",
                      "540_form_5006": 93, "540_form_5007": ""},
        }.items():
            pdf = PdfReader(io.BytesIO(filled[key]), strict=True)
            fields = {k.split(".")[-1]: v.get("/V", "") for k, v in pdf.get_fields().items()}
            for name, value in expected.items():
                check(fields[name] == str(value), f"Minimum tax transfer {key} {name}")
    if sample == "annual-household25":
        # Additional exercise only for this variant. Verify the actual saved
        # values using agency names independent of the profile and JS writer.
        for key, expected in {
            "CAP": {"540P-1012": 120000, "540P-1031": 52911, "540P-2004": 240000,
                    "540P-2005": 123667, "540P-2007": 8143, "540P-2008": 7897, "540P-2009": 246},
            "CA540": {"540_form_3007": 246, "540_form_3010": 6887, "540_form_5006": 5087},
        }.items():
            fields = PdfReader(io.BytesIO(filled[key]), strict=True).get_fields()
            for name, value in expected.items():
                check(str(fields[name]["/V"]) == str(value), f"Linked minimum tax transfer {key} {name}")
    verify_print_sets(target, sample + "-amt", data, transfers, filled, print_check)
    print(sample, "minimum tax settlement and attachments verified")


def verify_payments(target, forms, sample, data, print_check):
    # Deliberately independent of the compiler's field indices.
    business = data["business"]
    expected = {}
    if business:
        check(set(data["vouchers"]) == {"CA3522", "CA3588"}, "business voucher scope")
        if sample in ("annual-due25", "fee-due25"):
            kind, name, amount = ("CA3522", "ca3522", 800) if sample == "annual-due25" else ("CA3588", "ca3588", 700)
            expected[kind] = (name, [None, None, "TEST LLC", "202500001234", None, "123456780",
                                         "123 DEMO", "FRESNO", "CA", "93701", "5595550123", str(amount)])
    else:
        check(set(data["vouchers"]) == {"1040V", "CA3582"}, "personal voucher scope")
        spouse = ["Other", "Example", "234-56-7890"] if data["joint"] else [None]*3
        fed, ca = data["lines"]["1040"].get("37"), data["lines"]["CA540"].get("114")
        if fed:
            expected["1040V"] = ("f1040v", ["123-45-6789", spouse[2], str(fed), "Test A", "O'Neil", *spouse[:2],
                                            "77 Example <A>", None, "Sacramento", "CA", "95814", None, None, None])
        if ca:
            expected["CA3582"] = ("ca3582-e-file", ["TEST", "A", "O'NEIL", "123-45-6789",
                "OTHER" if spouse[0] else None, None, "EXAMPLE" if spouse[1] else None, spouse[2],
                "77 EXAMPLE <A>", None, "SACRAMENTO", "CA", "95814", str(ca)])
    for kind in data["vouchers"]:
        path = Path(str(target) + "." + kind + ".pdf")
        check(path.is_file() == (kind in expected), sample + " payment scope")
        if kind not in expected:
            continue
        name, values = expected[kind]
        original, output = (forms / (name + ".pdf")).read_bytes(), path.read_bytes()
        reader = PdfReader(io.BytesIO(output), strict=True)
        names = {v.indirect_reference.idnum: k for k, v in reader.get_fields().items()}
        slots = reader.pages[0]["/Annots"]
        check(len(slots) == len(values), kind + " widgets")
        required = {}
        for slot, value in zip(slots, values):
            if value is None:
                check(not slot.get_object().get("/V"), "unexpected voucher entry")
            else:
                required[names[slot.idnum]] = value
        verify_filled(original, output, required, kind, print_check)
        print(sample, kind, "separate payment voucher verified")


def verify(folder, forms, sample, jar, browser=False, print_check=False, reference=None, linked_w2=None, live_vision=False):
    # Only execute the repository's own pure functions. Never run code from an archive.
    template = SOURCE.read_text(encoding="utf-8").replace(
        "__OFFLINE_OBLIGATIONS__", SOURCE.with_name("OfflinePartnerObligations.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_ORIGINALS__", SOURCE.with_name("OfflineOriginals.js").read_text(encoding="utf-8")).replace(
        "__MEMBER_BASIS__", SOURCE.with_name("OfflineMemberBasis.js").read_text(encoding="utf-8")).replace(
        "__MEMBER_MATCH__", SOURCE.with_name("OfflineMemberMatch.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_PDF__", SOURCE.with_name("OfflineTaxPdf.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_SETTLEMENT__", SOURCE.with_name("OfflineSettlement.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_CARE__", SOURCE.with_name("OfflineDependentCare.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_MINIMUM_TAX__", SOURCE.with_name("OfflineMinimumTax.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_DEPENDENTS__", SOURCE.with_name("OfflineDependents.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_RESIDENCE__", SOURCE.with_name("OfflineResidence.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_PARTNER_NOTICE__", SOURCE.with_name("OfflinePartnerNotice.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_CASH__", SOURCE.with_name("OfflineCashMethod.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_BUSINESS_ACTIVITY__", SOURCE.with_name("OfflineBusinessActivity.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_MEMBER_RECEIPTS__", SOURCE.with_name("OfflineMemberReceipts.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_SOCIAL_SECURITY__", SOURCE.with_name("OfflineSocialSecurity.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_INSTALLMENTS__", SOURCE.with_name("OfflineInstallments.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_RENTER__", SOURCE.with_name("OfflineRenterCredit.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_PARTNERSHIP_FILING__", SOURCE.with_name("OfflinePartnershipFiling.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_PAPER__", SOURCE.with_name("OfflinePaper.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_PAYMENTS__", SOURCE.with_name("OfflinePayments.js").read_text(encoding="utf-8")).replace(
        "__OFFLINE_REFUND__", SOURCE.with_name("OfflineRefund.js").read_text(encoding="utf-8"))
    script = template.split("<script>")[1].split("</script>")[0]
    sha = base64.b64encode(hashlib.sha256(script.encode()).digest()).decode()
    with zipfile.ZipFile(folder / f"official-{sample}.zip") as z:
        page = z.read("Start.html").decode()
        raw = re.search(r'<script type="application/json" id="source">([^<]+)</script>', page).group(1)
        check(page == template.replace("__SCRIPT_HASH__", sha).replace("__TRANSFER__", raw), "template or CSP changed")
        data = json.loads(raw)
        if data["business"]:
            import partnership_review
            profile = partnership_review.read(partnership_review.FORMS / "2025.json")
            _, expected = partnership_review.load_review(profile)
            check(data["partnershipReview"] == expected, "embedded disclosure edition")
        else:
            check(data["partnershipReview"] is None, "unexpected business review")
        if sample == "payroll-credit25":
            import verify_social_security
            verify_social_security.verify_2025(data["assembly"]["socialSecurity"], data["socialWageCap"])
        if sample == "installments25":
            import verify_installments
            verify_installments.verify_2025(data["assembly"]["installments"])
        label = sample
        keep_example = sample == "ordinary25" and browser and print_check
        guides = {"home": page} if keep_example else None
        # Same two LLCs and household. Only the confirmed W-2 withholding changed.
        corrected = sample == "ordinary-corrected25"
        if corrected:
            sample = "ordinary25"
        roster = sample == "roster25"
        electing = sample == "election25" or roster
        check(("B2" in data["originals"]) == data["business"], "B-2 template scope")
        check("123456789" not in page and "O'Neil" not in page, "Unexpected saved identity")
        # Keep the fixture out of the command line. The growing script also
        # exceeds the Windows process argument limit on some editions.
        with tempfile.TemporaryDirectory() as root:
            runner = Path(root) / "verify.cjs"
            runner.write_text(script.split("\nfunction start()")[0] + ARCHIVE_TEST + (ROSTER_TEST if roster else TEST), encoding="utf-8")
            target = Path(root) / "review.zip"
            peers = {"books25": ("household", "south"),
                     **dict.fromkeys(("annual-household25", "allocate25", "rental-qbi25", "rental-allocate25", "ordinary25"), ("north", "south"))}
            if sample in peers:
                for peer in peers[sample]:
                    prefix = {"ordinary25": "ordinary-", "books25": ""}.get(sample, "annual-")
                    if sample in ("allocate25", "rental-allocate25") and peer == "south":
                        prefix = "allocate-"
                    with zipfile.ZipFile(folder / f"official-{prefix}{peer}25.zip") as source:
                        page_text = source.read("Start.html").decode()
                        payload = re.search(r'<script type="application/json" id="source">([^<]+)</script>', page_text).group(1)
                        if keep_example:
                            check(page_text == template.replace("__SCRIPT_HASH__", sha).replace("__TRANSFER__", payload),
                                  "example LLC guide or CSP differs")
                            guides[peer] = page_text
                        Path(str(target) + "." + peer).write_text(payload, encoding="utf-8")
            result = subprocess.run(["node", str(runner), str(target), label], input=raw, text=True, encoding="utf-8",
                                    capture_output=True, timeout=30)
            check(result.returncode == 0, f"{sample} offline checks: {result.stderr[-1200:]}")
            transfers = json.loads(result.stdout)
            with zipfile.ZipFile(target) as archive:
                if not data["business"]:
                    check(len(archive.namelist()) == len(transfers), "unexpected review ZIP files")
                filled = {k: archive.read(("California" if k.startswith("CA") or (k == "A" and data["stateOnlyScheduleA"]) else "Federal") + "/" +
                                          k + "-review.pdf") for k in transfers}
            statements = check_archive(target, data, filled, print_check, sample in ("books25","members25")) if data["business"] else {}
            saved_jar = jar if label in ("annual-household25", "ordinary25") else None
            verify_print_sets(target, sample, data, transfers, filled | statements, print_check, forms, saved_jar)
            verify_payments(target, forms, sample, data, print_check)
            if sample in ("annual-household25", "allocate25", "rental-qbi25", "rental-allocate25", "ordinary25"):
                allocated = sample in ("allocate25", "rental-allocate25")
                verify_linked_returns(target, forms, print_check, allocated, jar, saved_jar)
                if sample == "annual-household25":
                    verify_member_filing(target, print_check)
                import verify_household_2025
                rentals = {"ordinary25": 2, "rental-qbi25": 2, "rental-allocate25": 1}.get(sample, 0)
                verify_household_2025.verify(target, allocated, reference, rentals, ordinary=sample=="ordinary25",
                                             withholding=(16400, 1750) if corrected else (16500, 1800))
                if sample == "ordinary25" and not corrected:
                    def confirm_fields(binary, fields, doc, count):
                        # The independent household benchmark has already compared all
                        # filled fields. PDFBox reads the same saved bytes via XFDF.
                        values = {}
                        for name, field in fields.items():
                            value = field.get("/V")
                            if value is None or str(value) == "":
                                continue
                            if field.get("/FT") == "/Btn":
                                if str(value) == "/Off":
                                    continue
                                value = str(value).removeprefix("/")
                                if "/Opt" in field:
                                    value = field["/Opt"][int(value)]
                            values[name] = str(value)
                        check(len(values) == count, "Incomplete second reader comparison")
                        reexport(saved_jar, binary, values, fields, doc)
                        print("PDFBox verified late original", doc, count, flush=True)
                    verify_household_2025.verify_late_household(target, confirm_fields if saved_jar else None)
            verify_member_receipts(target, forms, sample, data, print_check)
            verify_payroll_forms(target, forms, sample, data, print_check)
            verify_care(target, forms, sample, data, print_check)
            verify_minimum_tax(target, forms, sample, data, print_check)
            import verify_deposit
            verify_deposit.verify(target, forms, sample, data, print_check, verify_filled)
            check(("B2" in transfers) == electing, "B-2 must follow the explicit decision")
            optional = {"B2"} if data["business"] else set()
            if data["business"] and "J0" in data["lines"]["K1-01"]:
                optional.add("B1")
            check(set(data["originals"]) == {k.split("-")[0] for k in transfers} | optional, "unused original")
            if browser and sample in ("ordinary25","rental-allocate25","rental-qbi25","rental-qbi-loss25","allocate25","allocate-south25","direct-loss25","direct-split25","direct-cancel25","expense-llc25","expense-family25","expense-full25","expense-excess25","expense-zero25","expense-turn25","expense-profit25","four-loss25","five-loss25","ca-five-loss25","covered-loss25","split-mixed25","split-state25","split-us25","split-higher25","split-closing25","state-prior25","federal-prior25","only-ca25","only-us25","combined25","mixed25","offset25","annual-north25","annual-household25","service-north25","service-household25","surtaxes25","withheld25","operating25","payroll-credit25","payroll-extension25","payroll-household25","family25", "ocr-family25", "installments25", "wages25", "annual-due25", "fee-due25", "single25", "care25", "workpay25", "bank25", "ca-only25", "both-itemized25", "ocr-itemized25", "election25", "estimates25", "books25", "improvements25", "prior25", "basis25"):
                guide = Path(root) / "Start.html"
                guide.write_bytes(page.encode("utf-8"))
                test = Path(__file__).with_name("verify-offline-guide.cjs")
                subprocess.run(["node", str(test), str(guide), sample], check=True, timeout=60)
                if sample == "books25":
                    verify_paper_k1(Path(root), forms, data, print_check)
            if keep_example:
                example = verify_household_2025.example(target, guides)
            if linked_w2 is not None:
                check(label == "annual-household25" and browser and print_check, "Wrong linked photo case")
                photo = verify_household_2025.photo_example(target, folder, linked_w2, live_vision=live_vision)
        check(sorted(z.namelist()) == sorted(["Start.html"] + [key + ".pdf" for key in set(transfers)|optional]), "extra files")
        if optional:
            check(z.read("B2.pdf") == (forms/"f1065sb2.pdf").read_bytes(), "B-2 original")
        if electing and not roster:
            sample = "books25"  # same operating and member inputs, different private decisions and LLC payments
        import gc
        if roster:
            # PdfReader and the pages from the print comparisons reference
            # each other. Release them before rendering the individual copies.
            gc.collect()
        for position, (key, xml) in enumerate(transfers.items()):
            if roster and position and position % 4 == 0:
                gc.collect()
            binary = z.read(key + ".pdf")
            check(binary == (forms / (BLANKS[key.split("-")[0]] + ".pdf")).read_bytes(), key + " original changed")
            pdf = PdfReader(io.BytesIO(binary), strict=True)
            fields = pdf.get_fields()
            tree = et.fromstring(xml)
            check(tree.find(NS+"f").attrib["href"] == key + ".pdf", "wrong target")
            pairs = list(unpack(tree.find(NS+"fields")))
            values = dict(pairs)
            check(len(values) == len(pairs), "duplicate field")
            verify_filled(binary, filled[key], values, key, print_check)
            for name, value in pairs:
                check(name in fields and value, name)
                field = fields[name]
                if field['/FT'] == '/Btn':
                    if "/Opt" in field:
                        check(value in field["/Opt"], name)
                    else:
                        check('/'+value in field["/_States_"], name)
                if '/MaxLen' in field:
                    check(len(value) <= field['/MaxLen'], name)
            if key.startswith("CAK1-"):
                check(not any(f"Sch K-1 (568) Form - {n}" in values for n in (2015, 2027, 2035, 3074)),
                      "known California resident received a column (e) amount")
            if sample in ("state-prior25", "federal-prior25", "only-ca25", "only-us25"):
                us, ca = {"state-prior25":(2000,5000), "federal-prior25":(5000,2000),
                          "only-ca25":(0,5000), "only-us25":(5000,0)}[sample]
                check(("8582" in filled) == bool(us), "federal passive form inclusion")
                check("CA3801" in filled and "CAAdj" in filled, "California adjustment absent")
                expected = {
                    "CA3801": {"3801_2076":12000-ca,"3801_2077":12000-us,"3801_2104":us-ca},
                    "CA540": {"540_form_2019":112000-us,"540_form_2021":112000-max(ca,us),"540_form_2023":112000-ca}
                }
                if key == "CAAdj":
                    for b in [1063,3008,4033]:
                        check(values.get(f"540ca_form - {b}") == (str(ca-us) if ca>us else None), "Schedule CA B")
                        check(values.get(f"540ca_form - {b+1}") == (str(us-ca) if us>ca else None), "Schedule CA C")
                if key == "CA540":
                    check(values.get("540_form_2020") == (str(ca-us) if ca>us else None), "540 line 14")
                    check(values.get("540_form_2022") == (str(us-ca) if us>ca else None), "540 line 16")
                for field, amount in expected.get(key, {}).items():
                    check(values.get(field) == str(amount), f"{sample} {key} {field} expected {amount}")
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample in ("combined25", "mixed25", "offset25"):
                services = sample == "combined25"
                addition = {"combined25":960, "mixed25":320, "offset25":0}[sample]
                federal = 146451 if services else 117000
                income = 28500 if services else -3000
                expected = {
                    "8582": {"f1_14":149000, "f1_17":500, "f2_124":6500} if services else
                        {"f1_07":12000, "f1_14":128000, "f1_17":11000, "f1_19":23000, "f2_124":17000},
                    "E": {"f1_71":-19500 if services else -32000, "f1_74":13000 if services else 18400,
                          "f2_78":income},
                    "CA3801": {"3801_1014":149000 if services else 128000,
                            "3801_2076":-13000 if services else -18784, "3801_2077":-13000 if services else -18400,
                            "3801_2084":15480 if services else 12480, "3801_2085":15000 if services else 12000,
                            "3801_2088":14480 if services else 8000+addition,
                            "3801_2102":income+addition, "3801_2103":income, "3801_2104":addition,
                            "3801_3160":6500 if services else 16520},
                    "CA540": {"540_form_2019":federal, "540_form_2023":federal+addition},
                    "CAAdj": {"540ca_form - 1062":income, "540ca_form - 1064":addition, "540ca_form - 4034":addition},
                }
                if not services:
                    expected["CA3801"].update({"3801_3035":12480,"3801_3105":13216,"3801_3110":3304})
                check(("CAAdj" in filled) == bool(addition), "unexpected Schedule CA")
                if key == "CA540":
                    check(values.get("540_form_2022") == (str(addition) if addition else None), "net state addition")
                for field, amount in expected.get(key, {}).items():
                    matches = [v for k,v in pairs if k == field or k.endswith("." + field + "[0]")]
                    check(matches == [str(amount)], f"{sample} {key} {field} {matches} expected {amount}")
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample in ("ordinary25", "rental-qbi25", "rental-allocate25", "rental-qbi-loss25"):
                if sample == "rental-qbi-loss25":
                    expected = {"8995": {"f1_05":-15000, "f1_18":-15000, "f1_31":0, "f1_32":15000},
                                "1040": {"f2_03":0, "f2_31":3654}, "E": {"f1_71":-32000, "f1_74":15000}}
                    for field, amount in expected.get(key, {}).items():
                        check([v for k,v in pairs if k.endswith("." + field + "[0]")] == [str(amount)],
                              f"{sample} {key} {field}")
                if jar:
                    imported = roundtrip(jar, binary, xml, values, key)
                    reexport(jar, imported, values, fields, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample in ("annual-north25", "annual-south25", "annual-household25", "allocate-south25", "allocate25",
                          "service-north25", "service-south25", "service-household25"):
                verify_service_payments(sample, key, values)
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", "with PDFBox" if jar else "", flush=True)
                continue
            if sample in ("withheld25", "surtaxes25", "interest-surtax25", "zero-investment25", "phased-credit25", "reduced-credit25"):
                credit = sample == "withheld25"
                expected = {
                    "8959": {3:210000, 7:250000, 9:0, 20:0, 21:3135, 23:3045, 24:90, 26:90} if credit else
                            {3:260000, 9:90, 10:18470, 11:250000, 12:260000, 14:18470, 15:166, 20:256, 26:540},
                    "8960": {6:45000, 7:-20000, 8:25000, 22:25000, 23:304274, 24:250000, 25:54274, 26:25000, 27:950},
                    "1040": {19:90, 20:30090, 31:992} if credit else {15:2657, 16:49417, 19:540, 20:40540, 35:8877},
                    "S2": {15:1451, 22:256, 23:950}
                }
                if sample == "interest-surtax25":
                    expected = {"8960":{3:71000, 22:71000, 25:1000, 26:1000, 27:38},
                                "S2":{23:38}, "1040":{15:38, 35:18412}}
                elif sample == "zero-investment25":
                    expected = {"8959":{3:255000, 9:45, 20:45, 21:4193, 23:3698, 26:495},
                                "8960":{25:1000, 26:0, 27:0}, "1040":{15:45, 19:495, 31:2076}}
                elif sample in ("phased-credit25","reduced-credit25"):
                    reduced = sample == "reduced-credit25"
                    expected = {"8812":{15:1000,16:50,17:4350,19:4350} if reduced else {15:88000,16:4400},
                                "8960":{27:0}, "1040":{11:4350,19:1800,31:20666} if reduced else {11:0,19:2592,35:9756}}
                    if key == "8812":
                        choices = [v for n,v in pairs if ".c1_1[" in n]
                        check(choices == (["2"] if reduced else ["1"]), "Schedule 8812 line 12 decision")
                        if not reduced:
                            check(not any(n.endswith((".f1_17[0]",".f1_18[0]",".f1_19[0]")) for n,v in pairs),
                                  "Schedule 8812 must stop at line 12")
                if key in ("8959","8960"):
                    check(any(n.endswith(".f1_2[0]") and v=="123-45-6789" for n,v in pairs), "missing SSN on "+key)
                    check(any(n.endswith(".f1_1[0]") and "O'Neil" in v for n,v in pairs), "missing names on "+key)
                for widget, amount in expected.get(key, {}).items():
                    page_num = 2 if key == "1040" else 1
                    check(any(n.endswith(f".f{page_num}_{widget}[0]") and v==str(amount) for n,v in pairs),
                          f"{key} widget {widget} expected {amount}")
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if roster:
                # Check page 2 against each matching member copy, including both
                # sides of the Part I -> Part IV boundary and the final row.
                if key=="B2":
                    for page in [1,2]:
                        check(any(n.endswith(f".f{page}_1[0]") and v=="Studio LLC" for n,v in pairs), "B-2 entity")
                        check(any(n.endswith(f".f{page}_2[0]") and v=="12-3456780" for n,v in pairs), "B-2 EIN")
                    for i in range(32):
                        page,row = (1,i) if i<15 else (2,i-15)
                        alias = "owner"+chr(97+i//26)+chr(97+i%26)
                        for col, expected in enumerate(["Member "+alias, f"123-45-{i+1:04}", "I"]):
                            check(any(n.endswith(f".f{page}_{3+row*3+col}[0]") and v==expected for n,v in pairs), "B-2 row "+str(i+1))
                    for j,v in enumerate(["32","0","32"],86):
                        check(any(n.endswith(f".f1_{j}[0]") and t==v for n,t in pairs), "B-2 count")
                elif key=="1065":
                    check(any(n.endswith(".f4_03[0]") and v=="32" for n,v in pairs), "1065 election count")
                elif key.startswith(("K1-","CAK1-")):
                    i=int(key[-2:])
                    check(f"12345{i:04}" in values.values(), "member copy identity")
                    check("1000" in values.values(), "member income")
                if jar and key in ("B2","1065","K1-16","CAK1-32"):
                    roundtrip(jar,binary,xml,values,key)
                print(label,key,len(pairs),"original and field data verified",flush=True)
                continue
            if key == "1040":
                if data["kids"]:
                    marked = {n.split(".")[-1] for n, v in pairs if ".Row6[" in n and v == "1"}
                    check(marked == ({"c1_20[0]", "c1_23[0]"} if data["kids"] == 2 else {"c1_20[0]"}),
                          "wrong dependent student/disability widgets " + repr(marked))
                check(values["topmostSubform[0].Page1[0].f1_16[0]"] == "123456789", key)
                check(values["topmostSubform[0].Page2[0].f2_40[0]"] == "Writing & Editing", key)
                check("77 Example <A>" in values.values(), "xml escape")
                if sample in ["family25","ocr-family25","live-family25"]:
                    check(values["topmostSubform[0].Page2[0].f2_31[0]"] == "8382", "federal refund")
            if key == "CA540":
                check(values["540_form_1007"] == "123-45-6789", key)
                if sample in ["family25","ocr-family25","live-family25"]:
                    check(values["540_form_5007"] == "1800" and values["540_form_2030"] == "750", "CA refund")
            if sample == "single25" and key == "CA540":
                check(values["540_form_5006"] == "2474" and values["540_form_3011"] == "301", "CA due")
            if sample == "single25" and key == "1040":
                check(values["topmostSubform[0].Page2[0].f2_35[0]"] == "6954", "federal due")
            if key == "EIC":
                check("345-67-8901" in values.values(), "missing EIC child")
                for i, months in enumerate(["12", "7"][:data["kids"]]):
                    check(any(n.endswith(f".f1_{24+i}[0]") and v == months for n,v in pairs), "EIC months")
                check(not any(".c1_" in n for n in values), "unexpected EIC line 4 mark")
            def verify_fields(expected):
                for name, amount in expected.items():
                    check(any((n == name or n.endswith("." + name + "[0]")) and v == str(amount)
                              for n, v in pairs), f"{sample} {key} {name}")
            if key.startswith("K1-"):
                center = "e-file" if roster or sample == "expense-llc25" else "Ogden, UT" if sample == "annual-north25" else None
                check([v for n,v in pairs if n.endswith(".f1_8[0]")] == ([center] if center else []),
                      "Partnership filing center must follow the reviewed method")
            if sample.startswith("direct-"):
                # Compare independent expectations with the agency fields in the completed documents.
                income, transfer, primary, spouse, tax = {
                    "direct-loss25": (111000, -9000, None, -8000, 0),
                    "direct-same25": (123717, 4000, 4000, None, 565),
                    "direct-split25": (123152, 4000, 12000, -8000, 1695),
                    "direct-cancel25": (120000, 0, 0, None, 0),
                    "direct-small25": (120300, 300, 300, None, 0),
                    "direct-zero25": (123152, 4000, 12000, None, 1695),
                    "direct-exempt25": (112000, -8000, None, None, 0)
                }[sample]
                family = sample == "direct-loss25"
                ca = income + (320 if family else 0)
                for doc in ("CAAdj","CA3801","8582","8995","8812"):
                    check((doc in filled) == family, "unexpected household forms")
                check(("S2" in filled) == bool(tax), "unexpected SE tax schedule")
                expected = {
                    "1040":{"f1_75":income,"f2_01":income}, "S1":{"f1_09":transfer},
                    "E":{"f2_17":8000,"f2_42":8000,"f2_46":8000,"f2_78":transfer,"f2_15":0},
                    "CA540":{"540_form_2019":income,"540_form_2023":ca},
                    "S2":{"f1_15":tax}, "8812":{"f1_19":4400}, "8995":{"f1_31":800},
                    "8582":{"f1_14":124000,"f1_17":13000},
                    "CAAdj":{"540ca_form - 1064":320,"540ca_form - 4034":320},
                    "CA3801":{"3801_2084":-7680,"3801_2085":-8000,"3801_2104":320}
                }
                for doc, net in (("SE-primary",primary),("SE-spouse",spouse)):
                    check((doc in filled) == (net is not None), "unexpected recipient schedule")
                    if net is None: continue
                    adjusted = {-8000:-8000,0:0,300:277,4000:3694,12000:11082}[net]
                    expected[doc] = {"f1_5":net,"f1_6":net,"f1_7":adjusted,"f1_9":adjusted}
                    if adjusted >= 400:
                        expected[doc].update({"f1_21":tax,"f1_22":(tax+1)//2})
                    elif key == doc:
                        check(not any(n.endswith((".f1_21[0]",".f1_22[0]")) for n in values), "Schedule SE must stop")
                verify_fields(expected.get(key, {}))
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample.startswith("expense-") or sample in ("loss-earned25", "loss-exempt25"):
                if data["business"]:
                    tax = 800 if sample == "expense-llc25" else 0
                    amounts = {"expense-llc25":(0,-8000),"loss-earned25":(-12000,-8000),
                               "loss-exempt25":(0,0)}[sample]
                    total = -20000 + tax
                    expected = {
                        "1065":{"f1_34":tax, "f1_45":-20000, "f5_29":sum(amounts), "f5_31":30000},
                        "CA568":{"Form 568 - "+str(n):v for n,v in [
                            (4041,50000-tax),(4042,50000-tax),(4043,total),(5003,total),(6081,total),(6085,-20000)]}
                    }
                    if tax:
                        expected["CA568"]["Form 568 - 5106"] = tax
                    for i, (ordinary, gross) in enumerate([(-12000,18000),(-8000,12000)],1):
                        share = (480 if i == 1 else 320) if tax else 0
                        expected[f"K1-{i:02}"] = {"f1_34":ordinary, "Line14":"A", "f1_60":amounts[i-1],
                                                  "f1_61":"C", "f1_62":gross}
                        fields_to_check = [(2012,ordinary),(2014,ordinary+share)]
                        if tax:
                            fields_to_check.extend([(2013,share),(3072,share),(3073,share)])
                        expected[f"CAK1-{i:02}"] = {"Sch K-1 (568) Form - "+str(n):v for n,v in fields_to_check}
                else:
                    federal, change, schedule, released, passive = {
                        "expense-family25":(105000,0,-15000,4375,True),
                        "expense-full25":(103000,480,3000,5000,True),
                        "expense-excess25":(107800,200,7800,200,True),
                        "expense-zero25":(108000,0,8000,0,False),
                        "expense-turn25":(107700,480,7700,300,True),
                        "expense-profit25":(108000,180,8000,0,False)
                    }[sample]
                    check(("CAAdj" in filled) == bool(change), "Schedule CA income difference")
                    for doc in ("8582","CA3801"):
                        check((doc in filled) == passive, "unexpected loss schedule set")
                    expected = {
                        "1040":{"f1_75":federal,"f2_01":federal}, "S1":{"f1_09":schedule},
                        "E":{"f2_78":schedule, "f2_15":released}, "8812":{"f1_19":4400},
                        "CA540":{"540_form_2019":federal, "540_form_2023":federal+change},
                        "CAAdj":{"540ca_form - 1064":change,"540ca_form - 4034":change},
                        "CA3801":{"3801_2102":schedule+change,"3801_2103":schedule,"3801_2104":change}
                    }
                    if sample == "expense-family25":
                        expected["CA3801"].update({"3801_2084":-1231, "3801_2085":-4375})
                verify_fields(expected.get(key, {}))
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample in ("four-loss25","five-loss25","ca-five-loss25","covered-loss25"):
                covered = sample == "covered-loss25"
                check("CAAdj" not in filled and "8582" in filled and "CA3801" in filled, "wrong schedule set")
                allowed = 14000 if covered else 15000
                verify_fields({"E":{"f2_78":-allowed}, "S1":{"f1_09":-allowed},
                               "1040":{"f1_73":120000-allowed}, "CA540":{"540_form_2023":120000-allowed}}.get(key, {}))
                if key in ("8582", "CA3801"):
                    state = key == "CA3801"
                    rows = {"four-loss25":"AB","five-loss25":"BC" if state else "ABC",
                            "ca-five-loss25":"ABC" if state else "BC","covered-loss25":"ABCD"}[sample]
                    def field(n):
                        return f"3801_{3000+n}" if state else f"f2_{n:02d}"
                    for i, letter in enumerate(rows, start=0 if covered else 2):
                        amount = 5000 + 1000*"ABCD".index(letter)
                        for top, offset in [(101 if state else 70, 4), (134 if state else 98, 3)]:
                            row = top + 5*i
                            verify_fields({field(row):"Example LLC "+str("ABCD".index(letter)+1), field(row+1):"Sch E 28"+letter,
                                           field(row+2):amount, field(row+offset):amount})
                    held = (0 if covered else 25000) + sum(5000 + 1000*"ABCD".index(x) for x in rows)
                    verify_fields({field(133 if state else 97):held,field(160 if state else 124):held})
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample.startswith("split-"):
                if sample == "split-mixed25":
                    check("CAAdj" not in filled, "fully offset change belongs only on loss schedules")
                    verify_fields({
                        "8582":{"f2_09":7000, "f2_10":1000, "f2_79":3200, "f2_107":4800},
                        "CA3801":{"3801_3042":2000, "3801_3043":1000, "3801_3110":750,
                                  "3801_3143":2250, "3801_2089":-4800, "3801_2088":-2250,
                                  "3801_2076":-27750, "3801_2077":-25200},
                        "E":{"f1_74":25200, "f2_20":4800, "f2_78":-15000},
                        "1040":{"f1_73":105000}, "CA540":{"540_form_2023":105000}
                    }.get(key, {}))
                else:
                    us, ca = {"split-state25":(0,2000), "split-us25":(3000,0),
                              "split-higher25":(2000,5000), "split-closing25":(5000,5000)}[sample]
                    check(("8582" in filled) == bool(us), "US only includes its own losses")
                    check(("CAAdj" in filled) == (us != ca), "Schedule CA must reflect the change")
                    verify_fields({
                        "E":{"f2_15":us, "f2_78":8000-us}, "S1":{"f1_09":8000-us},
                        "1040":{"f1_73":108000-us}, "8582":{"f1_08":us},
                        "CA3801":{"3801_1008":ca, "3801_2076":-ca, "3801_2077":-us, "3801_2104":us-ca},
                        "CA540":{"540_form_2019":108000-us, "540_form_2023":108000-ca}
                    }.get(key, {}))
                    if key == "CAAdj":
                        for b in [1063,3008,4033]:
                            check(values.get(f"540ca_form - {b}") == (str(ca-us) if ca>us else None), "Schedule CA B")
                            check(values.get(f"540ca_form - {b+1}") == (str(us-ca) if us>ca else None), "Schedule CA C")
                if jar:
                    roundtrip(jar, binary, xml, values, key)
                print(label, key, len(pairs), "original and field data verified", flush=True)
                continue
            if sample in ("workpay25", "ocr-workpay25", "tips25", "overtime25"):
                agi, tips, premium, total, taxable = {
                    "workpay25": (60000, 6000, 2000, 8000, 20500),
                    "ocr-workpay25": (108000, 3500, 500, 4000, 68500),
                    "tips25": (75001, 28000, 0, 25000, 34251),
                    "overtime25": (151999, 0, 15000, 12400, 123849)
                }[sample]
                check("S1A" in filled, "missing Schedule 1-A")
                if key == "1040":
                    verify_fields({"f2_04":total, "f2_06":taxable})
                    if sample == "workpay25":
                        verify_fields({"f2_31":9275})
                    if sample == "ocr-workpay25":
                        verify_fields({"f2_03":4000,"f2_31":2654})
                if key == "S1A":
                    verify_fields({"f1_02":"123-45-6789", "f1_03":agi, "f1_08":0, "f1_09":agi, "f2_23":total})
                    expected = {1, 2, 3, 8, 9}
                    threshold = 150000 if sample in ("tips25", "overtime25") else 300000
                    if tips:
                        expected.update([*range(10,19),21])
                        verify_fields({"f1_10":0 if sample == "tips25" else tips, "f1_11":0, "f1_12":tips,
                                       "f1_13":0, "f1_14":tips, "f1_15":min(tips,25000), "f1_16":agi,
                                       "f1_17":threshold, "f1_18":agi-threshold, "f1_21":min(tips,25000)})
                    if premium:
                        expected.update([*range(22,29),31])
                        verify_fields({"f1_22":premium, "f1_23":0, "f1_24":premium, "f1_25":min(premium,12500),
                                       "f1_26":agi, "f1_27":threshold, "f1_28":agi-threshold, "f1_31":total-tips})
                        if sample == "overtime25":
                            expected.update([29,30])
                            verify_fields({"f1_29":1, "f1_30":100})
                    check({n.split(".")[-1] for n, _ in pairs} ==
                          {f"f1_{i:02d}[0]" for i in expected} | {"f2_23[0]"}, "Schedule 1-A skipped rows")
            if sample in ("bank-cents25", "bank25", "bank-threshold25", "bank-loss25", "ocr-bank25"):
                amount, refund, state, rows = {
                    "bank-cents25": (2001,12253,-1478,[1500,500]),
                    "bank25": (2000,7921,1800,[1200,800]), "bank-threshold25": (1500,7886,1800,[]),
                    "bank-loss25": (2000,3294,-760,[2000]), "ocr-bank25": (2000,3404,1128,[1200,800])
                }[sample]
                check(("B" in transfers) == bool(rows), "Schedule B attachment threshold")
                if key == "1040":
                    verify_fields({"f1_59":amount,"f2_31":refund})
                    if sample == "bank-cents25":
                        verify_fields({"f1_57":131500,"f2_17":20000,"f2_18":121,"f2_20":20121})
                    if sample == "bank25":
                        verify_fields({"f2_18":200,"f2_20":6200})
                if key == "CA540":
                    verify_fields({"540_form_5007" if state > 0 else "540_form_5006":abs(state)})
                if key == "CAAdj":
                    verify_fields({"540ca_form - 1031":2000,"540ca_form - 1062":48000,
                                   "540ca_form - 4032":110000,"540ca_form - 6036":29950})
                if key == "B":
                    verify_fields({"f1_02":"123-45-6789","f1_31":amount,"f1_32":0,"f1_33":amount})
                    for index, gross in enumerate(rows):
                        verify_fields({f"f1_{3+2*index:02d}":f"Example Bank {index+1}", f"f1_{4+2*index:02d}":gross})
                    check({n.split(".")[-1]:v for n,v in pairs if ".c1_" in n} ==
                          {"c1_1[1]":"2", "c1_3[1]":"2"}, "Schedule B Part III no answers")
                if sample == "bank-loss25":
                    verify_fields({"8582":{"f1_14":122000,"f1_17":14000},
                                   "CA3801":{"3801_1014":122000,"3801_1017":14000},
                                   "S1":{"f1_09":-14000},"E":{"f1_71":-32000,"f1_74":14000,"f1_84":-14000}}.get(key,{}))
            if sample.startswith("high-"):
                taxable,regular,ca,net = {"high-cents25":(100000,11828,4375,8172),
                    "high-131499-25":(99999,11823,4375,8177),
                    "high-131500-25":(100000,11828,4375,8172),"high-180000-25":(148500,22498,8556,-2498)}[sample]
                if key == "1040":
                    verify_fields({"f2_31" if net > 0 else "f2_35":abs(net)})
                    check(str(taxable) in values.values() and str(regular) in values.values(), "federal table or worksheet")
                if key == "CA540":
                    verify_fields({"540_form_2030":ca})
                    check("540_form_2027 CB" in values, "California tax rate schedule")
            if sample in ("fees25", "ca-only25", "both-itemized25", "federal-only25", "neither25", "ocr-itemized25"):
                federal, state, refund, ca_refund = {
                    "fees25": (12800,11800,3054,1364),
                    "ca-only25": (17200,15400,3054,1436), "both-itemized25": (49500,32500,4947,1778),
                    "federal-only25": (31800,None,3090,1356), "neither25": (None,None,3054,1356),
                    "ocr-itemized25": (43900,30100,3662,1212)
                }[sample]
                check(("A" in transfers) == bool(federal) and ("CAAdj" in transfers) == bool(state),
                      "deductions must be elected independently")
                verify_fields({"1040":{"f2_31":refund}, "CA540":{"540_form_5007":ca_refund}}.get(key,{}))
                if key == "A":
                    verify_fields({"f1_2":"123-45-6789","f1_30":federal})
                    if sample == "both-itemized25":
                        verify_fields({"f1_5":4500,"f1_6":3500,"f1_7":18000,"f1_10":41000,
                                       "f1_11":40000,"f1_14":40000,"f1_15":4000,"f1_23":2000})
                if key == "CAAdj":
                    check((values.get("540ca_form - 5000 CB") == "Yes") == (sample in ("ca-only25","fees25")), "Schedule CA checkbox")
                    expected = {1001:"123-45-6789",1002:60000,1027:60000,6019:federal,6022:11000 if sample=="fees25" else state,
                                6028:108000 if sample=="ocr-itemized25" else 60000,
                                6029:2160 if sample=="ocr-itemized25" else 1200,6031:state,6036:state}
                    if sample == "fees25":
                        expected.update({6024:2000,6027:2000,6030:800})
                    if sample == "both-itemized25":
                        expected.update({5007:18000,5012:18000,5013:1000,6020:18000,6021:1000})
                    if sample == "ocr-itemized25":
                        expected.update({1062:48000,3007:108000,4032:108000,5003:8100,5004:900,5011:27500})
                    verify_fields({"540ca_form - "+str(k):v for k,v in expected.items()})
            if sample == "installments25":
                verify_fields({
                    "1040": {"f2_16":10146, "f2_20":1000, "f2_21":10000, "f2_27":1000,
                             "f2_29":12000, "f2_30":1854, "f2_31":854, "f2_34":1000},
                    "S3": {"f1_27":1000, "f1_37":1000},
                    "CA540": {"540_form_3011":1800, "540_form_3012":2600, "540_form_3018":4400,
                              "540_form_3027":1121, "540_form_4003":500, "540_form_4004":621, "540_form_5007":621}
                }.get(key, {}))
            if sample == "extension25":
                verify_fields({"1040": {"f2_27":405, "f2_28":405, "f2_29":6405, "f2_31":3459},
                               "S3": {"f1_27":405, "f1_37":405}}.get(key, {}))
            if sample == "ocr-estimates25":
                verify_fields({"1040": {"f2_27":250, "f2_28":250},
                               "S3": {"f1_27":250, "f1_37":250}}.get(key, {}))
            if key == "S3":
                check(any(name.endswith("f1_02[0]") and value == "123-45-6789" for name,value in pairs),
                      "extension payment identity")
            if sample == "rounded-payments25":
                verify_fields({
                    "1040": {"f2_17":6001, "f2_20":6001, "f2_21":501, "f2_29":6502, "f2_30":3556,
                             "f2_31":2556, "f2_34":1000},
                    "CA540": {"540_form_3011":1801, "540_form_3012":800, "540_form_3018":2601,
                              "540_form_3027":2157, "540_form_4003":500, "540_form_4004":1657,
                              "540_form_5007":1657}
                }.get(key, {}))
            if sample in ("estimates25", "ocr-estimates25"):
                activity = sample == "ocr-estimates25"
                verify_fields({
                    "1040": {"f2_17":6000, "f2_20":6000, "f2_21":1250 if activity else 501,
                             "f2_29":7500 if activity else 6501, "f2_30":5354 if activity else 3555,
                             "f2_31":4354 if activity else 2555, "f2_34":1000},
                    "CA540": {"540_form_3011":1800, "540_form_3012":575 if activity else 800,
                              "540_form_3018":2375 if activity else 2600, "540_form_3027":1679 if activity else 2156,
                              "540_form_4003":500, "540_form_4004":1179 if activity else 1656,
                              "540_form_5007":1179 if activity else 1656}
                }.get(key, {}))
            basis = sample.startswith("basis") or sample in ("ocr-basis25", "ocr-estimates25")
            if basis or sample == "negative-llc25":
                if sample in ("ocr-basis25", "ocr-estimates25"):
                    verify_fields({
                        "8582": {"f2_15":7000,"f2_18":7000,"f1_11":32000},
                        "CA3801": {"3801_3048":7000,"3801_2093":-7000},
                        "E": {"f2_25":7000,"f2_47":10000,"f2_78":32000},
                        "S1": {"f1_09":32000}, "1040": {"f1_73":92000,"f2_31":3854 if sample == "ocr-basis25" else 4354},
                        "8995": {"f1_11":-7000,"f1_31":2000}, "CA540": {"540_form_5007":1104 if sample == "ocr-basis25" else 1179}
                    }.get(key, {}))
                elif sample == "basis25":
                    verify_fields({
                        "8582": {"f1_08":7000, "f1_09":1000, "f1_17":15000, "f2_07":"Example LLC 2",
                                 "f2_09":7000, "f2_10":1000, "f2_79":3200, "f2_107":4800},
                        "CA3801": {"3801_3042":7000, "3801_3043":1000, "3801_3110":3200,
                                   "3801_3143":4800, "3801_2089":-4800},
                        "E": {"f1_74":25200, "f2_20":4800, "f2_47":-1800, "f2_78":-15000},
                        "S1": {"f1_09":-15000}, "1040":{"f1_73":105000, "f2_31":3654},
                        "CA540": {"540_form_5006":580}
                    }.get(key, {}))
                elif basis:
                    allowed = int(sample.split("-")[1])
                    verify_fields({"E":{"f2_15":allowed, "f2_78":8000-allowed},
                            "S1":{"f1_09":8000-allowed}, "8582":{"f1_08":allowed},
                            "CA3801":{"3801_1008":allowed}}.get(key, {}))
                elif key == "1065":
                    verify_fields({"f5_01":-20000, "f6_09":-8000, "f6_10":-12000, "f6_126":-20000, "f6_145":-20000})
                elif key == "CA568":
                    verify_fields({"Form 568 - "+str(n):amt for n, amt in
                            [(5125,-8000),(5126,-12000),(6065,-20000),(6085,-20000)]})
                elif key.startswith("K1-"):
                    first = key.endswith("01")
                    verify_fields({"Line20":"Z*", "f1_92":"STMT", "f1_14":50,
                                   "f1_16":60 if first else 40, "f1_28":-12000 if first else -8000,
                            "f1_31":3000 if first else 2000})
            prior = sample in ("prior25", "released25", "partner-prior25", "ocr-prior25")
            if prior:
                if key == "S1":
                    verify_fields({"f1_09": {"prior25": -3000, "released25": 7000, "partner-prior25": 0, "ocr-prior25": 39000}[sample]})
                if sample == "ocr-prior25":
                    if key == "8582":
                        verify_fields({"f1_05":6000, "f1_09":3000, "f1_11":39000,
                                       "f2_07":"Example LLC 2", "f2_10":3000, "f2_11":5000})
                    if key == "CA3801":
                        verify_fields({"3801_1005":6000, "3801_1009":3000, "3801_2088":5000, "3801_2103":39000})
                    if key == "E":
                        verify_fields({"f1_74":6000, "f1_84":22000, "f2_20":3000, "f2_21":8000,
                                       "f2_47":17000, "f2_78":39000})
                    if key == "1040":
                        verify_fields({"f2_31":3182})
                    if key == "CA540":
                        verify_fields({"540_form_5007":730})
                elif sample == "prior25":
                    if key == "8582":
                        verify_fields({"f1_05":14000,"f1_09":18000,"f1_11":-50000,"f1_12":44000,
                            "f1_14":128000,"f1_17":11000,"f1_19":25000,"f1_23":1000,"f1_29":13000,
                            "f1_31":11000,"f2_04":18000,"f2_06":6000,"f2_40":8250,"f2_46":2750,
                            "f2_74":24750,"f2_79":8250,"f2_84":6000,"f2_108":"Example LLC 1","f2_109":"Sch E 28A",
                            "f2_110":18000,"f2_111":6000,"f2_112":12000,"f2_123":64000,"f2_124":39000,"f2_125":25000})
                    if key == "CA3801":
                        verify_fields({"3801_"+str(n):v for n,v in {1005:14000,1009:18000,1011:-50000,
                            1012:44000,1017:11000,1019:25000,2010:2000,2076:-8250,2080:-2750,2084:0,
                            2088:8000,2102:-3000,2103:-3000,2104:0,3004:1000,3010:13000,3037:18000,
                            3115:6000,3144:"Example LLC 1",3145:"Sch E 28A",3148:12000,3160:39000}.items()})
                    if key == "E":
                        verify_fields({"f1_71":-32000,"f1_72":2000,"f1_74":8250,"f1_75":4750,"f1_82":2000,
                            "f1_83":13000,"f1_84":-11000,"f2_15":12000,"f2_16":12000,"f2_40":12000,
                            "f2_45":20000,"f2_46":12000,"f2_47":8000,"f2_78":-3000})
                    if key == "CA540":
                        verify_fields({"540_form_5006":1299})
                elif sample == "released25":
                    if key == "8582":
                        verify_fields({"f1_05":5000, "f1_11":7000, "f1_24":7000})
                        check(not any(n.endswith(".f1_12[0]") for n,v in pairs), "line 3 stop")
                    if key == "CA3801":
                        verify_fields({"3801_1005":5000,"3801_2076":7000})
                    if key == "E":
                        verify_fields({"f1_71":12000,"f1_74":5000,"f1_82":12000,"f1_83":5000,"f1_84":7000})
                else:
                    if key == "8582":
                        verify_fields({"f1_09":18000,"f1_11":-6000,"f1_19":12000,"f2_74":6000})
                        check(not any(n.endswith(".f1_17[0]") for n,v in pairs), "unexpected rental allowance")
                    if key == "CA3801":
                        verify_fields({"3801_1009":18000,"3801_2076":0,"3801_3160":6000})
                    if key == "E":
                        verify_fields({"f2_15":12000,"f2_16":12000,"f2_47":0})
            if sample == "loss25":
                def field(tag):
                    return next(v for n,v in pairs if n.endswith("." + tag + "[0]"))
                if key == "8582":
                    for name, expected in {"f1_04":40000, "f1_07":12000, "f1_11":-28000,
                                           "f1_14":128000, "f1_17":11000, "f1_19":23000,
                                           "f2_40":8800, "f2_101":13600, "f2_102":18400,
                                           "f2_124":17000, "f2_125":23000}.items():
                        check(field(name) == str(expected), "Form 8582 " + name)
                    check(field("f2_01") == "Example LLC 1", "passive K-1 classification")
                if key == "CA3801":
                    for number, expected in {1014:128000, 1017:11000, 1019:23000, 2004:-32000, 2006:-32000,
                                             2076:-18400, 2080:-4600, 2083:"Passive", 2087:"Nonpassive",
                                             2102:-3000, 2103:-3000, 2104:0, 3138:18400, 3160:17000,
                                             3161:23000}.items():
                        check(values["3801_" + str(number)] == str(expected), "Form 3801 " + str(number))
                if key == "E":
                    check([field(t) for t in ("f1_71","f1_74","f1_75","f1_84","f2_78")] ==
                          ["-32000","18400","4600","-23000","-3000"], "loss allowance on Schedule E")
                if key == "1040":
                    check(field("f1_73") == "117000" and field("f2_31") == "2214", "loss case AGI and refund")
                if key == "CA540":
                    check(values["540_form_5006"] == "1299", "loss case state tax due")
            improvements = sample in ("improvements25", "ocr-improvements25")
            combined = sample == "payroll-household25"
            earnings = combined or improvements or sample in ("earnings25", "ocr-earnings25")
            if earnings or sample in ("payroll25", "statement25", "books25"):
                def at(tag):
                    return next(v for n,v in pairs if n.endswith("." + tag + "[0]"))
                ocr = sample.startswith("ocr-")
                net = "44950" if improvements else "49500"
                se_deduction, se_tax = ("726","1451") if combined else ("1413","2825")
                if key == "1040":
                    check(at("f1_74") == se_deduction and at("f2_15") == se_tax, "1040 taxes")
                    if improvements:
                        check(at("f2_35" if ocr else "f2_31") == ("147" if ocr else "17"), "revised settlement")
                    else:
                        check(at("f2_35") == ("7331" if combined else "693" if ocr else "984"), "federal balance")
                if key == "CA540":
                    amount = ("460" if ocr else "3969") if improvements else ("4966" if combined else "184" if ocr else "4392")
                    check(values["540_form_5007" if ocr else "540_form_5006"] == amount, "CA settlement")
                if key == "E":
                    check([at("f1_71"),at("f1_72")] == (["12400","12550"] if improvements else ["12500","17000"]), "net rents")
                    check(at("f2_19") == "12000" and at("f2_24") == "8000" and at("f2_78") == net, "active income")
                if key in ("4562-A", "4562-B"):
                    first = key.endswith("A")
                    if improvements:
                        check([at("f1_" + str(i)) for i in (74,75,79,80,81,85)] ==
                              (["07/2025","330000","5500","12/2025","66000","100"] if first else
                               ["07/2025","33000","550","10/2025","13200","100"]), "line 19i rows")
                        if not first:
                            check(at("f1_25") == "4800", "prior building line 17")
                        check(at("f2_2") == ("5600" if first else "5450"), "line 22 depreciation")
                    else:
                        month, basis, amount = ("07/2025","330000","5500") if first else ("10/2025","132000","1000")
                        check(at("f1_74") == month and at("f1_75") == basis and at("f1_79") == at("f2_2") == amount, "building")
                    check(at("f1_2").endswith("rental " + key[-1]), "building identity")
                if key.startswith("SE-"):
                    spouse = key.endswith("spouse")
                    check(at("f1_2") == ("234-56-7890" if spouse else "123-45-6789"), "SE filer")
                    check(at("f1_14") == ("0" if spouse else "190000" if combined else "60000" if ocr else "120000"), "SE wage base")
                    check(at("f1_21") == ("1130" if spouse else "321" if combined else "1695") and at("f1_22") == ("565" if spouse else "161" if combined else "848"), "SE tax")
                if key == "S1":
                    check(at("f1_09") == net and at("f2_05") == at("f2_30") == se_deduction, "SE deduction")
                if key == "S2":
                    check(at("f1_15") == at("f2_24") == se_tax, "SE tax transfer")
                if key == "1065":
                    check(at("f5_29") == "20000" and at("f5_31") == "30000", "Schedule K")
                if key.startswith("K1-"):
                    if sample in ("statement25", "books25"):
                        check(at("Line20") == "Z*" and at("f1_92") == "STMT", "box 20 statement")
                    else:
                        check("STMT" not in values.values(), "unrequested statement")
                    a, c = ("12000","18000") if key.endswith("01") else ("8000","12000")
                    check(at("Line14") == "A" and at("f1_60") == a and at("f1_61") == "C" and at("f1_62") == c, "K-1 box 14")
            if sample == "cap25" and key == "SE-primary":
                check(any(n.endswith(".f1_14[0]") and v == "176100" for n,v in pairs), "wage limit")
                check(not any(n.endswith((".f1_17[0]", ".f1_18[0]", ".f1_19[0]")) for n in values), "skip 8d through 10")
                check(any(n.endswith(".f1_21[0]") and v == "268" for n,v in pairs), "Medicare only")
            if key == "E" and data["properties"]:
                if improvements:
                    check(any(n.endswith(".c1_1[0]") and v == "1" for n,v in pairs), "Schedule E question A")
                    choice = "1" if sample == "improvements25" else "2"
                    check(any(n.endswith(f".c1_2[{int(choice)-1}]") and v == choice for n,v in pairs), "Schedule E question B")
                    check(any(n.endswith(".f1_64[0]") and v == "Association dues" for n,v in pairs), "line 19 label")
                    check(any(n.endswith(".f1_65[0]") and v == "200" for n,v in pairs), "line 19 value")
                else:
                    check(any(n.endswith(".c1_1[1]") and v == "2" for n,v in pairs), "Schedule E A No")
                    check(not any(".c1_2[" in n for n,v in pairs), "unexpected Schedule E question B")
            if key == "E" and not basis and not prior and sample not in ("bank-loss25","loss25","cap25") and not earnings:
                get = lambda tag: next(v for n,v in pairs if n.endswith("." + tag + "[0]"))
                check(get("f1_3").startswith("1 Test") and get("f1_4").startswith("2 Test"), "property order")
                check(get("f1_71") == "14000" and get("f1_72") == "14000", "net rents")
                check(get("f2_16") == "12000" and get("f2_21") == "8000" and get("f2_78") == "48000", "Schedule E")
                check(get("f2_4") == "P" and get("f2_8") == "12-3456781", "Schedule E row 28")
            if key == "S1" and not basis and not prior and not earnings and sample not in ("bank-loss25","cap25"):
                check(any(n.endswith(".f1_09[0]") and v == ("-3000" if sample == "loss25" else "48000") for n,v in pairs), "Schedule 1")
            if key == "8995" and sample not in ("ocr-basis25","ocr-estimates25"):
                check(any(n.endswith(".f1_31[0]") and v == ("3855" if combined else "3717" if earnings else "3400" if sample == "ocr-prior25" else "4000") for n,v in pairs), "QBI deduction")
            if sample == "ocr-activity25" and key == "1040":
                check(values["topmostSubform[0].Page2[0].f2_31[0]"] == "2174", "revised federal refund")
            if sample in ("ocr-activity25","ocr-workpay25") and key == "CA540":
                check(values["540_form_5007"] == "190" and values["540_form_2030"] == "2866", "revised state refund")
                check("540_form_2026 CB" in values and "540_form_2027 CB" not in values, "CA table selection")
            if sample in ("household25","qbi25") and key == "CA540":
                check(values["540_form_5006"] == "4384" and values["540_form_2030"] == "7440", "CA liability")
                check("540_form_2027 CB" in values and "540_form_2026 CB" not in values, "CA schedule selection")
            if key.startswith(("K1-", "CAK1-")):
                amount = "12000" if (sample in ("negative-llc25","annual-due25","fee-due25","operating25","north25","members25","payroll25","statement25","books25")) == key.endswith("-01") else "8000"
                if sample == "negative-llc25": amount = "-" + amount
                if key.startswith("CA"):
                    check(all(values["Sch K-1 (568) Form - "+n] == amount for n in ("2012","2014")), "CA allocation")
                else:
                    check(any(n.endswith(".f1_34[0]") and v == amount for n,v in pairs), "member allocation")
            if key == "B2":
                for index, expected in enumerate(["Test LLC","12-3456780","Partner 1","123-45-6789","I",
                                                   "Partner 2","234-56-7890","I"],1):
                    check(any(n.endswith(f".f1_{index}[0]") and v==expected for n,v in pairs), "B-2 roster")
                for index, expected in enumerate(["2","0","2"],86):
                    check(any(n.endswith(f".f1_{index}[0]") and v==expected for n,v in pairs), "B-2 totals")
                check(len(pairs)==11, "extra B-2 rows")
            if key == "1065" and electing:
                check(any(n.endswith(".c4_6[0]") and v=="1" for n,v in pairs) and
                      any(n.endswith(".f4_03[0]") and v=="2" for n,v in pairs), "audit election")
                check(not any(".c4_6[1]" in n or re.search(r"\.f4_(0[4-9]|1[0-7])\[",n) for n,v in pairs),
                      "representative on electing return")
            if key == "CA568" and sample == "books25":
                for number in [1024,1025,1026,*range(2011,2023),*range(2025,2032),3003,3010,3012,3013,3014,3015,3017]:
                    name = f"Form 568 - {number} RB"
                    yes = number in [2014,2019,3012,3017] or (electing and number == 2030)
                    check(values[name] == ("Yes" if yes else "No"), "CA disclosure "+name)
                    # Test printed geometry separately from export names and /Opt order.
                    radio=fields[name]
                    token="/"+(str(radio["/Opt"].index(values[name])) if "/Opt" in radio else values[name])
                    selected, = [w.get_object() for w in radio["/Kids"] if token in w.get_object()["/AP"]["/N"]]
                    check((float(selected["/Rect"][0])<520)==yes, "CA Yes/No column "+name)
                check(not any(f"Form 568 - {n} RB" in values for n in [2023,2024,3016]), "inapplicable state field")
                for number,expected in [(3009,"Example Consulting"),(3018,"06/01/2024"),(3019,"800"),(3020,"07")]:
                    check(values[f"Form 568 - {number}"]==expected, "CA report or DBA")
                if electing:
                    for number,expected in [(1033,"650"),(1035,"400"),(1036,"1050"),(1038,"1050"),
                                            (1041,"250"),(2003,"100"),(2004,"150")]:
                        check(values[f"Form 568 - {number}"]==expected, "Form 568 payment or credit")
            if key.startswith("K1-"):
                check(not any(n.endswith(".c1_12[0]") for n,v in pairs), "unexpected K-3 attached")
            if key == "1065":
                check(not any(n.endswith(".c5_1[0]") for n,v in pairs), "unexpected Schedule K line 16a")
                check(any(n.endswith(".c5_2[0]") and v == "1" for n,v in pairs) ==
                      (sample in ("books25","members25") and not electing), "Schedule K line 16b")
                if sample == "books25" and not electing:
                    for page, numbers in [(2,[4,5,7,8,9,10,11,12,13]), (3,[1,2,5,6,9,10,11,12,13,14,15,16]), (4,[1,2,3,4,6])]:
                        for number in numbers:
                            check(any(n.endswith(f".c{page}_{number}[1]") and v=="2" for n,v in pairs), f"Schedule B page {page} checkbox {number}")
                    check(any(n.endswith(".c2_6[0]") and v=="1" for n,v in pairs), "Schedule B question 4")
                    for field in ("f3_6","f3_7","f3_8","f3_11"):
                        check(any(n.endswith(f".{field}[0]") and v=="0" for n,v in pairs), "Schedule B foreign count")
                    for number, expected in enumerate(["Sam","Lake","123 Demo","Fresno","CA","93701","5595550100"],4):
                        check(any(n.endswith(f".f4_{number:02}[0]") and v==expected for n,v in pairs), "Schedule B representative")
                    check(not any(".c3_3[" in n or ".c3_4[" in n or ".c4_5[" in n or ".f4_11[" in n for n,v in pairs),
                          "unexpected Schedule B elections or designated individual")
                required = sample in ("statement25","books25","members25","negative-llc25")
                choice = "1" if required else "2"
                check(any(n.endswith(f".c3_7[{int(choice)-1}]") and v == choice for n,v in pairs), "1065 question 16a")
                if required:
                    filed = "2" if sample == "members25" else "1"
                    check(any(n.endswith(f".c3_8[{int(filed)-1}]") and v == filed for n,v in pairs), "1065 question 16b")
                else:
                    check(not any(".c3_8[" in n for n,v in pairs), "unexpected 1065 question 16b")
                check(any(n.endswith(".c2_1[2]") and v == "3" for n,v in pairs), "domestic LLC")
                check(any(n.endswith(".f1_15[0]") and v == "04/07/2021" for n,v in pairs), "business date")
                check(any(n.endswith(".c2_3[0]") and v == "1" for n,v in pairs) == (sample in ("members25", "books25", "negative-llc25")), "question 2b")
            if key == "CA568":
                check(values["Form 568 - 1018"] == "06/08/2022" and
                      values["Form 568 - 2007"] == ("455210" if sample in ("statement25", "books25", "negative-llc25") else "541600"), "California details")
                check(values["Form 568 - 1015 RB"] == "(1) Cash", "LLC accounting method")
            if key == "B1":
                check(sample in ("members25", "books25", "negative-llc25"), "unexpected disclosure")
                owners = ["Partner 1","123-45-6789","United States","100" if electing else "60"]
                if sample == "negative-llc25" or electing:
                    owners.extend(["Partner 2","234-56-7890","United States","100" if electing else "50"])
                for index, amount in enumerate(owners,38):
                    check(any(n.endswith(f".f1_{index}[0]") and v == amount for n,v in pairs), "Schedule B-1 Part II")
            if key.startswith("K1-"):
                role = "c1_4[0]" if key.endswith("01") else "c1_4[1]"
                check(any(n.endswith("." + role) for n in values), "member role")
                check(any(n.endswith(".f1_13[0]") and v=="INDIVIDUAL" for n,v in pairs), "partner type")
            if key.startswith("CAK1-"):
                for tag, value in [("1027","No"), ("2004","Yes"), ("2005","No")]:
                    check(values["Sch K-1 (568) Form - "+tag+" RB"] == value, "California member classification")
            if sample in ("members25", "books25") and key.startswith(("K1-", "CAK1-")):
                pct, debt, capital = ("60","480","18000") if key.endswith("-01") else ("40","320","12000")
                if sample == "books25":
                    capital = "15600" if key.endswith("01") else "10400"
                if key.startswith("CA"):
                    for n, v in [(1028,pct),(1029,"0000"),(1045,debt),(2011,capital)]:
                        check(values["Sch K-1 (568) Form - " + str(n)] == v, "CA member details")
                else:
                    for n, v in [(14,pct),(25,debt),(31,capital)]:
                        check(any(k.endswith(f".f1_{n}[0]") and val == v for k,val in pairs), "federal member details")
            if sample in ("members25", "books25"):
                verify_books(key, pairs, sample == "books25")
            ordinary = "-20000" if sample == "negative-llc25" else "20000"
            if key == "1065":
                check(any(n.endswith(".f1_45[0]") and v == ordinary for n,v in pairs), "ordinary income")
                if sample == "operating25":
                    check(any(n.endswith(".f1_43[0]") and v == "4500" for n,v in pairs), "federal line 21")
            if key == "CA568":
                gross = "300000" if sample == "fee-due25" else "30000"
                other = {"negative-llc25":"50000", "fee-due25":"280000"}.get(sample, "10000")
                for number,value in [(4041,other), (4043,ordinary), (2010,"2"), (5003,ordinary),
                                     (7001,gross), (7011,gross), (7025,gross)]:
                    check(values["Form 568 - "+str(number)] == value, "California LLC line")
            if jar:
                if sample in ("workpay25", "ocr-workpay25", "bank25", "ocr-bank25", "bank-loss25", "ca-only25", "both-itemized25", "ocr-itemized25", "ocr-basis25", "books25", "extension25", "installments25", "estimates25", "ocr-estimates25"):
                    reexport(jar, filled[key], values, fields, key)
                imported = roundtrip(jar, binary, xml, values, key)
                if sample in ("annual-household25", "allocate25"):
                    reexport(jar, imported, values, fields, key)
            print(label, key, len(pairs), "original and field data verified", "with PDFBox" if jar else "", flush=True)
        if linked_w2 is not None:
            (folder / "2025-w2-to-returns.zip").write_bytes(photo)
            print("Saved verified photo journey in 2025-w2-to-returns.zip", flush=True)
        if keep_example:
            (folder / "2025-six-returns.zip").write_bytes(example)
            print("Saved synthetic walkthrough in 2025-six-returns.zip", flush=True)


def verify_case(args):
    # PDFium state is process-local. Each case creates its own private temporary
    # directory and browser. Never share a PDFium handle across threads.
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    logging.getLogger("pypdfium2._helpers.document").setLevel(logging.ERROR)
    try:
        verify(*args)
    except Exception as error:
        raise RuntimeError(f"Verification failed for {args[2]}") from error
    finally:
        # A worker can validate the entire edition in one process.
        import gc
        gc.collect()


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("folder", type=Path)
    cli.add_argument("forms", type=Path)
    cli.add_argument("--windows-ocr", action="store_true")
    cli.add_argument("--live-vision", action="store_true", help="Require actual live image replies for both 2025 households")
    cli.add_argument("--linked-w2", type=Path, help="Include the pinned 2025 synthetic W-2 and six review PDFs")
    cli.add_argument("--workers", type=int, choices=range(1, 5), default=1,
                     help="Isolate up to four synthetic kits in separate verification processes")
    cli.add_argument("--print-check", action="store_true", help="Compare printed widgets with originals using pypdfium2 and Pillow")
    cli.add_argument("--browser", action="store_true", help="Test offline guide interactions and downloads in Playwright Chromium")
    cli.add_argument("--pdfbox", type=Path, help="Optional Apache PDFBox 3.0.8 application JAR")
    cli.add_argument("--open-tax-solver-archive", type=Path,
                     help="Build the pinned 2025 OpenTaxSolver sources and compare synthetic household PDFs")
    opts = cli.parse_args()
    if opts.linked_w2 and not ((opts.windows_ocr or opts.live_vision) and opts.print_check and opts.browser):
        cli.error("--linked-w2 requires an image source, --browser and --print-check")
    if opts.print_check:
        import pypdfium2 as pdfium
        if "XFA" not in pdfium.PDFIUM_INFO.flags:
            print("PDFium print check covers AcroForm. XFA data is checked separately.")
            logging.getLogger("pypdfium2._helpers.document").setLevel(logging.ERROR)
    if opts.pdfbox:
        check(hashlib.sha512(opts.pdfbox.read_bytes()).hexdigest() == PDFBOX_SHA512, "Unrecognized PDFBox binary")
    samples = ["ordinary25","ordinary-corrected25","rental-qbi25","rental-allocate25","rental-qbi-loss25","allocate25","allocate-south25","direct-loss25","direct-same25","direct-split25","direct-cancel25","direct-small25","direct-zero25","direct-exempt25","loss-earned25","loss-exempt25","expense-llc25","expense-family25","expense-full25","expense-excess25","expense-zero25","expense-turn25","expense-profit25","four-loss25","five-loss25","ca-five-loss25","covered-loss25","split-mixed25","split-state25","split-us25","split-higher25","split-closing25","state-prior25","federal-prior25","only-ca25","only-us25","combined25","mixed25","offset25","annual-north25","annual-south25","annual-household25","service-north25","service-south25","service-household25","zero-investment25","interest-surtax25","phased-credit25","reduced-credit25","surtaxes25","withheld25","operating25","payroll-credit25","payroll-extension25","payroll-household25","installments25","annual-due25","fee-due25","care25","care-low25","workpay25","tips25","overtime25","bank-cents25","high-cents25","bank25", "bank-loss25", "bank-threshold25", "high-131499-25", "high-131500-25", "high-180000-25", "fees25", "ca-only25", "both-itemized25", "federal-only25", "neither25", "roster25","election25","extension25", "estimates25", "rounded-payments25", "wages25", "family25", "single25", "household25", "qbi25", "north25", "south25", "loss25", "prior25", "released25", "partner-prior25", "members25", "payroll25", "earnings25", "cap25", "improvements25", "statement25", "books25", "negative-llc25", "basis25", "basis-0-25", "basis-3000-25", "basis-5000-25"] + (["ocr-workpay25","ocr-bank25", "ocr-itemized25", "ocr-family25", "ocr-activity25", "ocr-earnings25", "ocr-improvements25", "ocr-prior25", "ocr-basis25", "ocr-estimates25"] if opts.windows_ocr else [])
    for enabled, prefix in [(opts.windows_ocr, "ocr"), (opts.live_vision, "live")]:
        if enabled:
            for key in ("annual-north25", "annual-south25", "annual-household25", "family25"):
                scanned = (opts.folder / f"forms-{prefix}-{key}.txt").read_text(encoding="utf-8")
                check(scanned and scanned == (opts.folder / f"forms-{key}.txt").read_text(encoding="utf-8"),
                      f"Linked {prefix} and deterministic run differ for {key}")
    check(len(samples) == len(set(samples)), "duplicate verification case")
    references = {}
    if opts.open_tax_solver_archive:
        import household_reference_2025
        references = household_reference_2025.prepare(opts.open_tax_solver_archive)
        check(set(references) == {"annual-household25", "allocate25", "rental-qbi25", "rental-allocate25", "ordinary25"} and
              set(references).issubset(samples), "Expected all five household reference cases")
    cases = [(opts.folder, opts.forms, sample, opts.pdfbox, opts.browser, opts.print_check, references.get(sample),
              opts.linked_w2 if sample == "annual-household25" else None, opts.live_vision) for sample in samples]
    if opts.workers == 1:
        for case in cases:
            verify_case(case)
    else:
        from concurrent.futures import ProcessPoolExecutor
        import multiprocessing
        with ProcessPoolExecutor(opts.workers, mp_context=multiprocessing.get_context("spawn")) as pool:
            for _ in pool.map(verify_case, cases):
                pass
    print(f"Verified {len(cases)} synthetic kits")
