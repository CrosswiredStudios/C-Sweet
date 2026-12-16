// Runs only on the synthetic Start.html checked by verify-official-kit.py.
// Playwright and Chromium are optional developer dependencies.
"use strict";
const assert = require("node:assert/strict");
const {readFile,writeFile} = require("node:fs/promises");
const {pathToFileURL} = require("node:url");
const {chromium} = require(process.env.CSWEET_TEST_PLAYWRIGHT || "playwright");

// The synthetic LLC walkthrough clicks dozens of download buttons in rapid
// succession. Space out bursts so Chromium can accept each download. Never
// retry a missed click or skip an expected document.
const downloads=[];
async function download(page, button, filename) {
    if(downloads.length===8) {
        const delay=1100-(performance.now()-downloads.shift());
        if(delay>0) await new Promise(resolve=>setTimeout(resolve,delay));
    }
    const [download] = await Promise.all([page.waitForEvent("download"), button.click()]);
    downloads.push(performance.now());
    assert.equal(download.suggestedFilename(), filename);
    try {
        return await readFile(await download.path());
    } finally {
        await download.delete();
    }
}

async function saveForm(page,id,pdf=false) {
    const row = page.locator("#documents details").filter({hasText:"Save " + id + " data"});
    if (await row.getAttribute("open") === null) await row.locator("summary").click();
    const name = "Save "+id+(pdf ? " review PDF" : " data (.xfdf)");
    const bytes = await download(page,row.getByRole("button",{name,exact:true}),id+(pdf ? "-review.pdf" : ".xfdf"));
    if (pdf) {
        assert.equal(bytes.subarray(0,5).toString(),"%PDF-");
        assert(bytes.toString("latin1").includes(" /Prev "));
        return bytes;
    }
    return bytes.toString("utf8");
}

async function verifyPrepared(page,business,reference=null) {
    const box=page.locator("#preparedReturns"), approve=box.locator("input[type=checkbox]"), save=box.locator("button");
    const confirm=async dest=>{
        assert(await save.isDisabled());
        await approve.first().check();
        assert(await save.isDisabled());
        await approve.last().check();
        const file=await download(page,save,"2025-"+dest+"-filled.zip");
        assert(file.includes("START.txt") && !file.includes("-review.pdf") && !file.includes(".xfdf"));
        assert(await save.isDisabled() && !(await approve.first().isChecked()));
        return file;
    };
    const check=box.locator("#compareFilled"), input=check.locator("input"), status=check.locator("[aria-live]");
    async function compare(buffer,pattern) {
        assert(await input.isDisabled());
        await approve.first().check();
        assert(await input.isDisabled());
        await approve.last().check();
        await input.setInputFiles({name:"PRIVATE.zip",mimeType:"application/zip",buffer});
        await status.filter({hasText:pattern}).waitFor();
        assert(!/PRIVATE|123456789|123-45-6789/.test(await status.innerText()));
        assert.equal(await input.inputValue(),"");
        assert(await save.isDisabled() && await input.isDisabled());
        assert(!(await approve.first().isChecked()) && !(await approve.last().isChecked()));
    }
    const file=await confirm(business?"LLC":"personal");
    await check.locator("summary").click();
    const damaged=Buffer.from(file);
    damaged[damaged.indexOf("START.txt")+10]^=1;
    await compare(damaged,/Saved set differs/);
    await compare(file,/Saved set matches this review/);
    // Reconcile the scripted browser interview with the numbered PDFs
    // independently checked by verify_household_2025, not just its own save.
    if(reference) await compare(reference,/Saved set matches this review/);
    assert(file.includes(business?"Federal/001-1065.pdf":"Federal/001-1040.pdf"));
    assert(file.includes(business?"California/001-CA568.pdf":"California/001-CA540.pdf"));
    if(!business) {
        for(const key of ["4562-A","4562-B","E","8995","SE-primary","SE-spouse"]) assert(file.includes("-"+key+".pdf"));
        assert(file.includes("Federal copy required."));
        for(const key of ["1040","4562-A","4562-B","E","8995","SE-primary","SE-spouse"]) {
            assert(new RegExp("Federal-Copy/[0-9]{3}-"+key+"[.]pdf").test(file.toString("latin1")));
        }
        return;
    }
    assert(file.includes("applicable waiver") && file.includes("-StatementA-02.pdf"));
    assert(!file.includes("Member/") && !file.includes("K3Notice"));
    await approve.first().check();
    await approve.last().check();
    await box.locator("select").selectOption("K1-01");
    assert(!(await approve.first().isChecked()));
    const member=await confirm("K1-01");
    await compare(file,/Saved set differs/);
    await compare(member,/Saved set matches/);
    for(const key of ["K1-01","CAK1-01","StatementA-01","ObligationX-01","CAReceipts-01"]) assert(member.includes("-"+key+".pdf"));
    for(const key of ["-02.pdf","-1065.pdf","-CA568.pdf","ScheduleK-","north@example.org"]) assert(!member.includes(key));
    for(const key of ["K1Guide","CAK1Guide","K3Notice"]) assert(member.includes("Member/"+key+"-01.pdf"));
    assert(member.includes("Deliver the enclosed Schedule K-3 notice"));
    await box.locator("select").selectOption("K1-02");
    assert.equal(await status.innerText(),"");
    await compare(member,/Saved set differs/);
    const second=await confirm("K1-02");
    await compare(second,/Saved set matches/);
    for(const key of ["K1Guide","CAK1Guide"]) assert(second.includes("Member/"+key+"-02.pdf"));
    assert(!second.includes("-01.pdf") && !second.includes("K3Notice"));
    assert(second.includes("Schedule K-3 notice previously received"));
}

async function verifyOriginals(page,business,identified) {
    const panel=page.locator("#originals");
    for(const code of ["US","CA"]) {
        const packet=await download(page,panel.locator('[data-region="'+code+'"]'),
            "2025-"+(business?"LLC":"personal")+"-"+code+"-originals.zip");
        assert.equal(packet.readUInt32LE(0),0x04034b50);
        assert(packet.includes("START.txt"));
        assert(packet.includes(identified?"Includes private details":"Identity omitted"));
        const first=business?(code==="US"?"1065":"CA568"):(code==="US"?"1040":"CA540");
        for(const ext of ["pdf","xfdf"]) assert(packet.includes("001-"+first+"/"+first+"."+ext));
        if(business) assert(!packet.includes(code==="US"?"/CAK1-01.":"/K1-01."));
        else for(const copy of ["4562-A","4562-B"]) assert(packet.includes("/"+copy+".xfdf"));
    }
    const doc=business?"K1-01":"4562-A";
    const data=await saveForm(page,doc);
    await panel.locator("#compareSaved summary").click();
    const select=panel.locator("#compareSaved select"), file=panel.locator("#compareSaved input[type=file]");
    await select.selectOption(doc);
    const status=panel.getByRole("status");
    async function compare(xml,pattern) {
        await file.setInputFiles({name:"export.xfdf",mimeType:"application/vnd.adobe.xfdf",buffer:Buffer.from(xml)});
        await page.waitForFunction(re=>new RegExp(re).test(document.querySelector("#originals [role=status]").textContent),
            pattern.source);
        assert.equal(await file.inputValue(),"");
        assert(!/PRIVATE|123456789|123-45-6789/.test(await status.innerText()));
    }
    await compare(data,/identical to the original/);
    await compare(data.replace("<fields>",'<fields>\n'),/expected values match/);
    assert(!/Missing|Different|additional/.test(await status.innerText()));
    await compare(data.replace(/<value>[^<]*<\/value>/,"<value>PRIVATE</value>"),/Different/);
    await compare(data.replace(/<value>[^<]*<\/value>/,"<value/>"),/Missing or blank/);
    await compare(data.replace("</fields>",'<field name="PRIVATE"><value>PRIVATE</value></field></fields>'),/1 additional/);
    await compare(data.replace("</fields>","<field name='blank'></field></fields>"),/expected values match/);
    assert(!/Missing|Different|additional/.test(await status.innerText()));
    const fields=data.split("<fields>")[1].split("</fields>")[0];
    await compare(data.replace("</fields>",fields+"</fields>"),/unmodified UTF-8/);
    await compare('<!DOCTYPE xfdf SYSTEM "https://invalid.example/test">'+data,/unmodified UTF-8/);
    await compare("x".repeat(1048577),/up to 1 MiB/);
    await select.selectOption(business?"K1-02":"4562-B");
    assert.equal(await status.innerText(),"");
    await compare(data,/Different|Missing/);
    if(!business) {
        // PDFBox exports the numeric /Opt state, including "0" for a checked choice.
        await select.selectOption("CA540");
        const state=await saveForm(page,"CA540");
        const label="<value>No use tax is owed.</value>";
        assert(state.includes(label));
        await compare(state.replace(label,"<value>0</value>"),/expected values match/);
        assert(!/Missing|Different|additional/.test(await status.innerText()));
        await compare(state.replace(label,"<value>1</value>"),/Different · noUseTax/);
    }
    await panel.locator("#compareSaved summary").click();
}

async function saveBundle(page,business,additional=0) {
    const zip=await download(page,page.locator("#downloads button"),"2025-"+(business?"LLC":"personal")+"-review.zip");
    assert.equal(zip.readUInt32LE(0),0x04034b50);
    assert.equal(zip.readUInt32LE(zip.length-22),0x06054b50);
    const count = await page.locator("#documents details").count();
    const attachments = business ? 4+additional : 0;
    assert.equal(zip.readUInt16LE(zip.length-12),count+attachments);
    if(business) for (const file of ["California/CA568-B21","Federal/ScheduleK-20c","Federal/StatementA-01","Federal/StatementA-02"])
        assert(zip.includes(file+"-review.pdf"));
    assert(zip.includes("Federal/"+(business?"1065":"1040")+"-review.pdf"));
    assert(zip.includes("California/"+(business?"CA568":"CA540")+"-review.pdf"));
    assert(!zip.includes("Start.html"));
    return zip;
}

async function savePrint(page,region,count,business=false) {
    const label=region==="CA"?"California":"Federal";
    const button=page.locator("#printSets").getByRole("button",{name:"Save "+label+" print review",exact:true});
    const bytes=await download(page,button,"2025-"+(business?"LLC-":"")+region+"-print-review.pdf");
    assert(bytes.subarray(0,8).toString()==="%PDF-1.7");
    const text=bytes.toString("latin1");
    const pages=Number(text.match(/\/Type \/Pages \/Count (\d+)/)[1]);
    if(count!==undefined) assert.equal(pages,count);
    assert.match(await page.locator("#printSets").innerText(),new RegExp(label+" · "+pages+" pages"));
    assert(!/\/AcroForm|\/JavaScript|\/Annots|\/XFA/.test(text));
    return bytes;
}

async function federalPaperCounts(page,information) {
    for(const [key,count] of Object.entries({income:1,information,employment:0,excise:0,other:0}))
        await page.locator("#required-"+key).fill(String(count));
}
async function verifyPaperK1(page) {
    const center=page.locator("#centerQuestion select"), review=page.locator("#review");
    const panel=page.locator("#paperK1");
    const plan=page.locator('#paperReview [data-form="1065"] select');
    assert.equal(await panel.count(),0);
    await center.selectOption("paper");
    await federalPaperCounts(page,8);
    await page.locator("#paperVerified").check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    await plan.selectOption("required");
    assert.equal(await panel.count(),0);
    await plan.selectOption("below");
    const dir=require("node:path").dirname(process.argv[2]);
    const blank=await download(page,panel.locator("button").first(),"2025-K1-blank.pdf");
    await writeFile(dir+"/paper-blank.pdf",blank);
    const check=panel.locator("input"), button=panel.locator("button").last();
    await check.first().check();
    assert(await button.isDisabled());
    await check.last().check();

    // Never depend on a developer owning the licensed font. Only this synthetic
    // page supplies a test face via the native browser font API.
    await page.evaluate(()=>{
        const native=window.FontFace;
        window.restoreFace=()=>window.FontFace=native;
        window.FontFace=function(family,source) {
            window.requestedFace=source;
            if(!window.testMode) throw Error();
            const face=new native(family,'local("Arial")');
            if(window.testMode==="hold") {
                const load=face.load.bind(face);
                face.load=()=>new Promise(resolve=>{window.finishLoad=()=>resolve(load());});
            }
            return face;
        };
    });
    const unexpected=[];
    const capture=file=>unexpected.push(file.suggestedFilename());
    page.on("download",capture);
    await button.click();
    assert.match(await panel.getByRole("status").innerText(),/unavailable/);
    assert.equal(await page.evaluate(()=>window.requestedFace),'local("HelveticaLTStd-Light")');
    await page.evaluate(()=>window.testMode="hold");
    await button.click();
    await plan.selectOption("sent");
    assert.equal(await panel.count(),0);
    await page.evaluate(async()=>{window.finishLoad();await document.fonts.ready;});
    await plan.selectOption("below");
    assert(!await check.first().isChecked() && !await check.last().isChecked());
    await check.first().check();
    await check.last().check();
    await page.evaluate(()=>{
        window.testMode="test";
        const proto=CanvasRenderingContext2D.prototype, measure=proto.measureText;
        proto.measureText=function(value){return measure.call(this,value.repeat(100));};
        window.restoreMetrics=()=>proto.measureText=measure;
    });
    await button.click();
    await panel.getByRole("status").filter({hasText:"cannot print at the required size"}).waitFor();
    await page.evaluate(()=>window.restoreMetrics());
    page.off("download",capture);
    assert.deepEqual(unexpected,[]);
    const printed=await download(page,button,"2025-K1-private-print.pdf");
    await writeFile(dir+"/paper-print.pdf",printed);
    assert.equal(await page.evaluate(()=>{window.restoreFace();return document.fonts.size;}),0);
    assert(!printed.includes(Buffer.from("123456789").toString("hex")));
    for(const n of ["01","02"]) await writeFile(dir+"/paper-"+n+".xfdf",await saveForm(page,"K1-"+n));
    await center.selectOption("electronic");
    assert.equal(await panel.count(),0);
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
}

async function verifyLlcPayment(page,sample) {
    const annual=sample==="annual-due25", kind=annual?"CA3522":"CA3588";
    const card=page.locator('#payments [data-form="CA568"]');
    for(const input of await page.locator("#checks input").all()) await input.check();
    await page.locator("#activity select").selectOption("none");
    await page.locator("#personal").check();
    const fields=await page.locator("#identity input:visible, #identity select:visible").all();
    const values=["Test LLC","123 Demo","Fresno","93701","123456780","202500001234","Consulting","Design",
        "541600","541600","2021-04-07","2022-06-08","cash","25000",
        "Partner One","1 Demo","Fresno","93701","123456789","manager",
        "Partner Two","2 Demo","Fresno","93701","234567890","otherMember"];
    assert.equal(fields.length,values.length);
    for(const [i,field] of fields.entries()) {
        if(await field.evaluate(e=>e.tagName==="SELECT")) await field.selectOption(values[i]);
        else await field.fill(values[i]);
    }
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    const filing=page.locator("#paperReview");
    const ca=filing.locator('[data-form="CA568"]'), us=filing.locator('[data-form="1065"]');
    assert.match(await us.innerText(),/item C/);
    assert.match(await ca.innerText(),/questions I/);
    assert.equal(await us.locator("select").count(),0);
    const statePlan=ca.locator("select");
    await statePlan.selectOption("waiver");
    assert.doesNotMatch(await ca.innerText(),/94257-/);
    if(annual) assert.match(await ca.innerText(),/separate annual tax/);
    else assert.match(await ca.innerText(),/payment method/);
    await card.locator("summary").click();
    if(annual) assert.match(await card.innerText(),/2024 in the footer/);
    else {
        await card.locator("select").selectOption("paper");
        assert.match(await card.innerText(),/waiver/);
        assert.equal(await card.locator("button").count(),0);
        await verifyMailChecks(ca,"94257-0501");
        await card.locator("select").selectOption("paid");
        assert.doesNotMatch(await ca.innerText(),/94257-/);
        await verifyMailChecks(ca,"94257-0500");
        await statePlan.selectOption("sent");
        assert.match(await ca.innerText(),/Do not file again/);
        assert.doesNotMatch(await ca.innerText(),/94257-/);
        await statePlan.selectOption("waiver");
    }
    await card.locator("select").selectOption(annual?"check":"efile");
    assert.doesNotMatch(await ca.innerText(),/94257-/);
    if(!annual) assert.match(await ca.innerText(),/e-filed return/);
    const button=card.locator("button"), confirmed=card.locator("input[type=checkbox]");
    await confirmed.check();
    await button.click();
    assert.match(await card.getByRole("alert").innerText(),/contact number/);
    const phone=card.locator("input[type=tel]");
    await phone.fill("5595550123");
    assert.equal(await confirmed.isChecked(),false);
    await confirmed.check();
    const pdf=await download(page,button,"2025-"+kind+"-review.pdf");
    for(const value of ["5595550123",annual?"800":"700","123456780","202500001234"])
        assert(pdf.includes("/V <"+Buffer.from(value).toString("hex")+">"));
    assert(!pdf.includes("/V <"+Buffer.from("123456789").toString("hex")+">"));
    await card.locator("select").selectOption("online");
    assert.equal(await phone.count(),0);
    assert.equal(await card.locator("button").count(),0);
    const center=page.locator("#centerQuestion select");
    await center.selectOption("paper");
    assert.equal(await us.count(),0);
    assert.match(await page.locator("#federalPaperBasis").innerText(),/10-point Helvetica Light Standard/);
    const status=page.locator("#federalPaperBasis [role=status]");
    const verifiedOffice=page.locator("#paperVerified"), waiver=page.locator("#irsWaiver");
    assert(await verifiedOffice.isDisabled());
    await federalPaperCounts(page,9);
    assert.match(await status.innerText(),/10 required returns during 2025 .*E-filing required/);
    assert(await verifiedOffice.isDisabled());
    await page.locator("#review").click();
    assert(await page.locator("#result").isHidden());
    assert.equal(await us.count(),0);
    await page.locator("#required-information").fill("8");
    assert.match(await status.innerText(),/9 required returns during 2025 .*Below both/);
    await verifiedOffice.check();
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    const federal=us.locator("select");
    assert.equal(await statePlan.inputValue(),"");
    await federal.selectOption("required");
    assert.doesNotMatch(await us.innerText(),/84201-/);
    await federal.selectOption("below");
    assert.match(await us.innerText(),/10-point Helvetica Light Standard/);
    await verifyMailChecks(us,"84201-0011");
    assert.equal(await federal.locator('option[value="waiver"]').count(),0);
    await page.locator("#required-employment").fill("1");
    assert(await page.locator("#result").isHidden());
    assert(!await verifiedOffice.isChecked());
    assert(await verifiedOffice.isDisabled());
    assert.equal(await us.count(),0);
    await waiver.check();
    assert(!await verifiedOffice.isChecked());
    await verifiedOffice.check();
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.equal(await federal.locator('option[value="below"]').count(),0);
    await federal.selectOption("waiver");
    assert.doesNotMatch(await us.innerText(),/84201-/);
    assert.match(await us.innerText(),/10-point Helvetica Light Standard/);
    await verifyMailChecks(us,"84201-0011");
    await center.selectOption("electronic");
    assert(!await waiver.isChecked());
    assert(!await verifiedOffice.isChecked());
    assert.equal(await page.locator("#required-income").inputValue(),"");
    assert.equal(await us.count(),0);
    await page.locator("#review").click();
    await federal.selectOption("electronic");
    assert.match(await us.innerText(),/authorized electronic/);
    assert.doesNotMatch(await us.innerText(),/84201-/);
    assert.equal(await us.locator('option[value="below"]').count(),0);
    assert.doesNotMatch(await filing.innerText(),/123456780|Partner Two|5595550123/);
    const date=page.locator("#llcFilingDate"), charge=page.locator("#llcCharges");
    const verified=page.locator("#llcChargesVerified"), review=page.locator("#review");
    await date.fill("2026-12-15");
    assert.equal(await card.count(),0);
    assert.match(await page.locator("#llcDeadlines").innerText(),/Past the California/);
    await review.click();
    assert.match(await ca.innerText(),/line 20/);
    await card.locator("summary").click();
    assert.equal(await card.locator("select").count(),0);
    await charge.fill("25.50");
    await review.click();
    assert.match(await page.locator("#error").innerText(),/whole dollars/);
    await charge.fill("25");
    await verified.check();
    await charge.fill("33");
    assert(!(await verified.isChecked()));
    await review.click();
    assert.match(await page.locator("#error").innerText(),/line 20/);
    await verified.check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.match(await page.locator("#payments").innerText(),/includes the \$33\.00/);
    const due=(annual?800:700)+33;
    assert((await card.locator("summary").innerText()).includes("$"+due+".00"));
    const result=await saveForm(page,"CA568");
    assert(result.includes("Form 568 - 2005") && result.includes("Form 568 - 2006"));
    await card.locator("summary").click();
    await card.locator("select").selectOption(annual?"check":"efile");
    await phone.fill("5595550123");
    await confirmed.check();
    const adjusted=await download(page,button,"2025-"+kind+"-review.pdf");
    assert(adjusted.includes("/V <"+Buffer.from(annual?"800":"733").toString("hex")+">"));
    await date.fill("2026-12-16");
    assert.equal(await charge.inputValue(),"");
    assert(!(await verified.isChecked()));
    assert.equal(await card.count(),0);
    await page.locator("#clear").click();
    assert.equal(await card.count(),0);
    assert.equal(await ca.count(),0);
}

async function verifyMailChecks(card,address) {
    const checks=await card.locator('input[type="checkbox"]').all();
    assert(checks.length>=3);
    for(const box of checks) {
        assert.equal(await card.locator("button").count(),0);
        assert(!(await card.innerText()).includes(address));
        await box.check();
    }
    assert((await card.innerText()).includes(address));
    assert.equal(await card.locator("button").count(),1);
    await checks[0].uncheck();
    assert(!(await card.innerText()).includes(address));
    await checks[0].check();
}

async function verifyResidence(page) {
    const field=id=>page.locator("#"+id);
    const review=field("review"), result=field("result"), error=field("error");
    for(const box of await page.locator("#checks input").all()) await box.check();
    await review.click();
    const blank=await saveForm(page,"CA540");
    assert.doesNotMatch(blank,/540_form_1029|540_form_1028/);
    await field("personal").check();
    const fields=await page.locator("#identity input").all();
    const identity=["Test","Gray","123456789","1980-03-10","A","Writing",
        "Demo","Sample","234567890","1985-04-07","","Sales",
        "77 Example Street","","Sacramento","95814"];
    assert.equal(fields.length,identity.length);
    for (const [i,input] of fields.entries()) await input.fill(identity[i]);
    await review.click();
    assert.match(await error.innerText(),/prior-year California/);
    await field("residenceMode").selectOption("none");
    await review.click();
    assert.equal(await error.innerText(),"");
    assert.doesNotMatch(await saveForm(page,"CA540"),/540_form_102[89]|540_form_103[0-4]/);
    await field("residenceMode").selectOption("different");
    assert(await result.isHidden());
    await field("filingCounty").fill("Fresno");
    await field("physicalStreet").fill("PO Box 23");
    await field("physicalCity").fill("Fresno");
    await field("physicalZip").fill("93701");
    await review.click();
    assert.match(await error.innerText(),/physical California/);
    await field("physicalStreet").fill("89 Demo Street");
    await field("primarySuffix").selectOption("JR");
    await field("spousePrior").fill("Previous");
    await field("spouseFund").check();
    await field("contactScope").selectOption("state");
    await field("contactPhone").fill("55955");
    await review.click();
    assert.match(await error.innerText(),/contact/);
    await field("contactPhone").fill("5595550123");
    await field("contactEmail").fill("synthetic@example.org");
    await review.click();
    assert.equal(await error.innerText(),"");
    const state=await saveForm(page,"CA540"), us=await saveForm(page,"1040");
    for(const value of ["89 Demo Street","Fresno","Previous","5595550123","synthetic@example.org"])
        assert(state.includes(value) && !us.includes(value));
    assert(!state.includes("540_form_1029"));
    assert(us.includes("Gray JR") && us.includes("c1_7[0]") && !us.includes("c1_6[0]"));
    await field("residenceMode").selectOption("same");
    await field("filingCounty").fill("Sacramento");
    assert.equal(await field("physicalStreet").inputValue(),"");
    await field("contactScope").selectOption("");
    assert.equal(await field("contactPhone").inputValue(),"");
    assert.equal(await field("contactEmail").inputValue(),"");
    await field("applyCalifornia").fill("100");
    await field("reviewRent").check();
    assert.equal(await field("applyCalifornia").count(),0);
    await review.click();
    assert.match(await error.innerText(),/renter/);
    for(const [id,value] of [["paid","yes"],["exempt","no"],["owner","yes"],["spouse","no"],["apart","yes"]])
        await field("rent-"+id).selectOption(value);
    assert.match(await field("balances").innerText(),/1,416/);
    await field("rent-owner").selectOption("no");
    assert(await field("rent-apart").isHidden());
    assert.equal(await field("rent-apart").inputValue(),"");
    assert.match(await field("balances").innerText(),/1,476/);
    assert.equal(await field("applyCalifornia").inputValue(),"");
    assert(!(await field("acceptRent").isChecked()));
    await field("acceptRent").check();
    await review.click();
    assert.equal(await error.innerText(),"");
    const updated=await saveForm(page,"CA540");
    assert(updated.includes("540_form_1029") && updated.includes("1476"));
    assert.doesNotMatch(updated,/89 Demo|synthetic@example.org/);
    const record=field("renterRecord");
    await record.locator("summary").click();
    const home=record.locator("fieldset").first();
    const inputs=await home.locator("input").all();
    const details=["Private rental","2025-01-01","2025-12-31","Owner Of Home","42 Test Rd","5595550102"];
    await inputs[0].fill(details[0]);
    const print=record.getByRole("button",{name:"Print private qualification record"});
    await print.click();
    assert.match(await record.getByRole("alert").innerText(),/Complete rental/);
    for(const [i,input] of inputs.entries()) await input.fill(details[i]);
    await page.evaluate(()=>{window.print=()=>{window.recordText=document.querySelector("#statement").innerText;};});
    await print.click();
    const evidence=await page.evaluate(()=>window.recordText);
    for(const value of [...details,"$120.00","Do not mail"]) assert(evidence.includes(value));
    assert.equal(await inputs[0].inputValue(),"");
    assert.equal(await field("statement").textContent(),"");
    assert(!evidence.includes("123456789"));
    await inputs[0].fill(details[0]);
    const stale=await inputs[0].elementHandle();
    assert(!(await saveForm(page,"CA540")).includes(details[0]));
    await field("rent-exempt").selectOption("yes");
    assert.equal(await stale.evaluate(e=>e.value),"");
    assert.equal(await record.textContent(),"");
    assert(await result.isHidden());
    assert.match(await field("balances").innerText(),/1,356/);
    await field("residenceMode").selectOption("none");
    assert.equal(await field("filingCounty").inputValue(),"");
    await field("clear").click();
    assert(!(await field("spouseFund").isChecked()));
    assert.equal(await field("spousePrior").inputValue(),"");
    assert.equal(await field("residenceMode").inputValue(),"");
    assert.equal(await field("rent-paid").inputValue(),"");
}

async function verifyInstallments(page) {
    const input=id=>page.locator("#"+id);
    const mode=input("installmentMode"), review=input("review"), box=input("installments");
    assert.equal(await mode.inputValue(),"manual");
    assert.match(await box.innerText(),/Check the prior-year exceptions/);
    await mode.selectOption("regular");
    await review.click();
    assert.match(await input("error").innerText(),/prior-year figure/);
    for(const [id,value] of Object.entries({usAgi:"150001",usTax:"5000",caAgi:"150000",caTax:"2000",caWithheld:"1200"}))
        await input(id).fill(value);
    await review.click();
    assert.match(await input("error").innerText(),/regular installment conditions/);
    assert.match(await box.innerText(),/target \$5,500\.00/);
    assert.match(await box.innerText(),/2025-06-16/);
    assert.match(await box.innerText(),/\$1,124\.75/);
    assert.match(await box.innerText(),/\$509\.70/);
    await input("installmentScope").check();
    for(const item of await page.locator("#checks input").all()) await item.check();
    await review.click();
    assert.equal(await input("error").innerText(),"");
    assert.match(await box.innerText(),/Form 1040 line 38 blank/);
    assert.match(await box.innerText(),/Form 540 line 113 blank/);
    assert.match(await box.innerText(),/FTB can calculate and bill/);
    const federal=await saveForm(page,"1040");
    assert.doesNotMatch(federal,/150001|5000/);
    await input("usTax").fill("0");
    assert(await input("result").isHidden());
    assert.equal(await input("installmentScope").isChecked(),false);
    assert.equal(await input("acceptInstallments").isChecked(),false);
    assert.match(await box.innerText(),/prior-year exception applies/);
    await mode.selectOption("manual");
    assert.equal(await input("usAgi").inputValue(),"");
    assert.equal(await input("caWithheld").inputValue(),"");
    await mode.selectOption("regular");
    await input("caTax").fill("4001");
    await input("clear").click();
    assert.equal(await mode.inputValue(),"manual");
    assert.equal(await input("caTax").inputValue(),"");
}

async function verifyTiming(page) {
    const field=id=>page.locator("#"+id), box=field("installments");
    const review=field("review"), error=field("error");
    assert.match(await field("balances").innerText(),/overpayment \$1,854\.00.*overpayment \$1,121\.00/);
    await field("installmentMode").selectOption("regular");
    for(const [id,value] of Object.entries({usAgi:"120000",usTax:"10000",caAgi:"120000",caTax:"4000",caWithheld:"1000"}))
        await field(id).fill(value);
    assert.match(await box.innerText(),/prior overpayment of \$100\.00/);
    await field("usPeriod3").fill("11000");
    await field("caPeriod3").fill("2600");
    await review.click();
    assert.match(await error.innerText(),/Allocate exactly/);
    await field("usPeriod3").fill("10000");
    await review.click();
    assert.match(await error.innerText(),/Allocate exactly/);
    await field("caPeriod3").fill("2200");
    assert.match(await box.innerText(),/\$2,032\.85/);
    assert.match(await box.innerText(),/\$245\.33/);
    await field("installmentScope").check();
    for(const item of await page.locator("#checks input").all()) await item.check();
    await review.click();
    assert.equal(await error.innerText(),"");
    assert.equal((await box.innerText()).match(/Possible underpayment/g).length,2);
    assert.match(await saveForm(page,"1040"),/1854/);
    assert.match(await saveForm(page,"CA540"),/1121/);
    const draft=await saveForm(page,"1040");
    await page.evaluate(()=>{window.print=()=>{window.reviewText=document.querySelector("#statement").innerText;};});
    await field("printInstallments").click();
    const evidence=await page.evaluate(()=>window.reviewText);
    for(const phrase of ["$2,032.85","$245.33","Do not attach","Form 2210","FTB 5805"])
        assert(evidence.includes(phrase));
    assert.equal(await field("statement").textContent(),"");
    for(const [key,value] of [["us","10000"],["ca","2200"]]) {
        await field(key+"Period3").fill("");
        assert(await field("printInstallments").isHidden());
        assert(await field("result").isHidden());
        await field(key+"Period0").fill(value);
    }
    assert.equal((await box.innerText()).match(/cover each regular/g).length,2);
    await field("installmentScope").check();
    await field("acceptInstallments").check();
    await review.click();
    assert.equal(await error.innerText(),"");
    assert.equal(await saveForm(page,"1040"),draft);
    await field("clear").click();
    assert.equal(await field("caPeriod0").inputValue(),"");
    assert.equal(await field("usPeriod0").inputValue(),"");
    assert.equal(await field("installmentMode").inputValue(),"manual");
}

async function verifyPayments(page) {
    await verifyInstallments(page);
    const box=page.locator("#payments");
    const federal=box.locator('[data-form="1040"]');
    const state=box.locator('[data-form="CA540"]');
    for(const input of await page.locator("#checks input").all()) await input.check();
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    const paper=page.locator("#paperReview");
    assert.match(await paper.innerText(),/Complete the identity step/);
    assert.equal(await paper.locator("select").count(),0);
    assert.match(await federal.innerText(),/\$6,954\.00/);
    assert.match(await state.innerText(),/\$2,474\.00/);
    await federal.locator("summary").click();
    await federal.locator("select").selectOption("check");
    assert.match(await federal.innerText(),/include identity/);
    assert.equal(await box.locator("button").count(),0);
    await page.locator("#personal").check();
    assert.equal(await box.innerText(),"");
    await page.locator("#residenceMode").selectOption("same");
    await page.locator("#filingCounty").fill("Sacramento");
    const fields=await page.locator("#identity input").all();
    const identity=["Test","Gray","123456789","1980-03-10","A","Writing",
        "77 Example Street","","Sacramento","95814"];
    assert.equal(fields.length,identity.length);
    for (const [i,input] of fields.entries()) await input.fill(identity[i]);
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    for(const [card,kind,method,value,href] of [
        [federal,"1040V","check","6954","https://www.irs.gov/payments/direct-pay-with-bank-account"],
        [state,"CA3582","efile","2474","https://www.ftb.ca.gov/pay/bank-account/"]
    ]) {
        await card.locator("summary").click();
        const select=card.locator("select");
        await select.selectOption("online");
        const link=card.getByRole("link",{name:/Web Pay|Direct Pay/});
        assert.equal(await link.getAttribute("href"),href);
        assert.match(await link.getAttribute("rel"),/noreferrer/);
        assert.equal(await card.locator("button").count(),0);
        if(card===state) {
            await select.selectOption("paper");
            assert.match(await card.innerText(),/omit FTB 3582/);
            assert.equal(await card.locator("button").count(),0);
        }
        await select.selectOption(method);
        const save=card.locator("button");
        await save.click();
        assert.match(await card.getByRole("alert").innerText(),/unpaid balance/);
        for(const input of await card.locator("input").all()) await input.check();
        const pdf=await download(page,save,"2025-"+kind+"-review.pdf");
        assert(pdf.includes("/V <"+Buffer.from(value).toString("hex")+">"));
        assert.equal(await card.locator("input").last().isChecked(),false);
        await select.selectOption("paid");
        assert.match(await card.innerText(),/Do not pay twice/);
        assert.equal(await card.locator("button").count(),0);
        await select.selectOption(method);
        assert.equal(await card.locator("input:checked").count(),0);
    }
    const post=async (card,form,withCheck,expected)=>{
        const panel=paper.locator('[data-form="'+form+'"]');
        const period=panel.locator("select"), method=card.locator("select");
        const checkAll=async()=>{
            for(const input of await panel.locator("input").all()) await input.check();
        };
        const link=panel.getByRole("link",{name:"Current mailing addresses"});
        assert.equal(await link.getAttribute("rel"),"noreferrer noopener");
        assert.equal(new URL(await link.getAttribute("href")).hostname,form==="1040"?"www.irs.gov":"www.ftb.ca.gov");
        await method.selectOption("");
        await period.selectOption("paper");
        assert.match(await panel.innerText(),/Choose the payment/);
        await method.selectOption(withCheck);
        assert(!(await panel.innerText()).includes(expected));
        await checkAll();
        assert((await panel.innerText()).includes(expected));
        await page.evaluate(()=>{window.print=()=>{window.postText=document.querySelector("#statement").innerText;};});
        await panel.getByRole("button",{name:"Print private checklist"}).click();
        const output=await page.evaluate(()=>window.postText);
        assert(output.includes(expected));
        assert.doesNotMatch(output,/123456789|123-45-6789|Test Gray|Example Street|6954|2474|5595550123/);
        assert.equal(await page.locator("#statement").textContent(),"");
        await panel.locator("input").first().uncheck();
        assert(!(await panel.innerText()).includes(expected));
        await checkAll();
        await method.selectOption("online");
        assert.equal(await panel.locator("input:checked").count(),0);
        assert(!(await panel.innerText()).includes(expected));
        if(form==="1040") {
            await checkAll();
            assert.match(await panel.innerText(),/84201-0002/);
        } else {
            assert.match(await panel.innerText(),/Confirm the destination/);
            await method.selectOption("efile");
            assert.match(await panel.innerText(),/Do not mail another/);
            assert.equal(await panel.locator("input").count(),0);
        }
        await period.selectOption("other");
        assert.match(await panel.innerText(),/Do not mail a duplicate/);
        assert.doesNotMatch(await panel.innerText(),/84201-0002|94267-0001|40293-1000/);
    };
    await post(federal,"1040","check","40293-1000");
    await post(state,"CA540","paper","94267-0001");
    await fields[1].fill("Revised");
    assert.equal(await paper.textContent(),"");
    assert.equal(await box.textContent(),"");
    await page.locator("#clear").click();
    assert.equal(await fields[2].inputValue(),"");
}

async function answerChildren(page) {
    const groups=await page.locator("#dependents fieldset").all();
    for(const [i,group] of groups.entries()) {
        const [home,student,disabled]=await group.locator("select").all();
        await home.selectOption(i?"overHalf":"12");
        await student.selectOption(i?"no":"yes");
        await disabled.selectOption(i?"yes":"no");
    }
}

async function verifyChildren(page) {
    const field=id=>page.locator("#"+id);
    const review=field("review"), error=field("error");
    assert.equal(await field("dependents").locator("select").count(),6);
    for(const box of await page.locator("#checks input").all()) await box.check();
    await review.click();
    assert.match(await error.innerText(),/Child 1/);
    assert(await field("result").isHidden());
    await answerChildren(page);
    assert(!await field("acceptChildren").isChecked());
    await field("childResidence1").selectOption("review");
    await field("acceptChildren").check();
    await review.click();
    assert.match(await error.innerText(),/Child 2.*residency/);
    await field("childResidence1").selectOption("overHalf");
    await field("acceptChildren").check();
    await review.click();
    assert.equal(await error.innerText(),"");
    const us=await saveForm(page,"1040"), eic=await saveForm(page,"EIC");
    assert.match(us,/c1_20\[0\]/);
    assert.match(us,/c1_23\[0\]/);
    assert.doesNotMatch(us,/c1_2[12]\[0\]/);
    assert.match(eic,/f1_24\[0\]"><value>12</);
    assert.match(eic,/f1_25\[0\]"><value>7</);
    assert.doesNotMatch(eic,/345-67|456-78|f1_0?[35]\[0\]/);
    await field("childStudent0").selectOption("no");
    assert(await field("result").isHidden());
    assert.equal(await field("downloads").locator("button").count(),0);
    await field("childResidence0").selectOption("born");
    await field("acceptChildren").check();
    await field("personal").check();
    await field("residenceMode").selectOption("none");
    const inputs=await page.locator("#identity input").all();
    const answers=["Test","Gray","123456789","1980-03-10","A","Writing",
        "Demo","Sample","234567890","1985-04-07","","Sales",
        "77 Example Street","","Sacramento","95814",
        "First","Child","345678901","2014-10-02","Child","Second","Child","456789012","2009-01-01","Child"];
    assert.equal(inputs.length,answers.length);
    for(const [i,input] of inputs.entries()) await input.fill(answers[i]);
    await review.click();
    assert.match(await error.innerText(),/birth year/);
    await inputs[19].fill("2025-10-02");
    await review.click();
    assert.equal(await error.innerText(),"");
    assert.doesNotMatch(await saveForm(page,"1040"),/c1_20\[0\]/);
    const final=await saveForm(page,"EIC");
    assert.match(final,/345-67-8901/);
    assert.match(final,/f1_24\[0\]"><value>12</);
    assert.doesNotMatch(final,/c1_/);
    await savePrint(page,"US",5);
    await savePrint(page,"CA");
    await saveForm(page,"1040",true);
    await saveBundle(page,false);
    await field("clear").click();
    assert(await field("result").isHidden());
    assert(await page.locator("#dependents select, #identity input").evaluateAll(items=>items.every(i=>!i.value)));
    assert(!await field("acceptChildren").isChecked());
}

async function verifySocialSecurity(page,sample) {
    const field=id=>page.locator("#"+id), output=field("result"), status=field("socialSecurity");
    const household=sample==="payroll-household25", extension=sample==="payroll-extension25"?100:0;
    const confirm=async()=>{for(const box of await page.locator("#checks input").all()) await box.check();};
    if(household) await page.locator("#activity select").selectOption("none");
    await field("socialUse").check();
    assert(await field("wageRecipients").isVisible());
    await field("wageOwner0").selectOption("primary");
    await field("wageOwner1").selectOption("primary");
    await field("socialEmployer1").selectOption("1");
    for(const [i,values] of [["109000","6820","1000"],["80000","4960.01","0"]].entries())
        for(const [j,key] of ["Wages","Tax","Tips"].entries()) await field("social"+key+i).fill(values[j]);
    await confirm();
    await field("review").click();
    assert.match(await field("error").innerText(),/payroll/);
    assert(await output.isHidden());
    await field("socialTax1").fill("4960");
    assert.match(await status.innerText(),/line 11 · \$862/);
    await field("socialEmployer1").selectOption("0");
    assert.match(await status.innerText(),/payroll/);
    await field("socialEmployer1").selectOption("1");
    await confirm();
    await field("review").click();
    assert.equal(await field("error").innerText(),"");
    assert(await output.isVisible());
    const xml=await saveForm(page,"S3");
    assert.match(xml,/f1_28\[0\]"><value>862</);
    assert(xml.includes('f1_37[0]"><value>'+(862+extension)+'</value>'));
    assert(!xml.includes("6820") && !xml.includes("4960"));
    assert((await saveForm(page,"1040")).includes("<value>"+(household?6469:464+extension)+"</value>"));
    await savePrint(page,"US",household?22:3);
    await savePrint(page,"CA",household?28:9);
    await saveForm(page,"S3",true);
    await saveBundle(page,false);
    if(!household) await field("applyFederal").fill("100");
    else {
        // The same spouse has both jobs. The other has positive Schedule SE earnings.
        await field("careUse").check();
        assert.equal(await field("wageOwner1").inputValue(),"primary");
        await field("careBenefits").fill("0");
        for(const i of [0,1]) {
            await field("careChild"+i).check();
            await field("carePaid"+i).fill("3000");
        }
        await field("careProvider0").fill("6000");
        await confirm();
        await field("review").click();
        assert.equal(await field("error").innerText(),"");
        const combined=await saveForm(page,"S3");
        assert.match(combined,/f1_04\[0\]"><value>1200</);
        assert.match(combined,/f1_25\[0\]"><value>1200</);
        assert.match(combined,/f1_28\[0\]"><value>862</);
        assert.match(combined,/f1_37\[0\]"><value>862</);
        assert((await saveForm(page,"1040")).includes("<value>5269</value>"));
        await savePrint(page,"US",24);
        await savePrint(page,"CA",30);
        await field("careUse").uncheck();
        assert.equal(await field("wageOwner0").inputValue(),"primary");
        assert.equal(await field("wageOwner1").inputValue(),"primary");
    }
    await field("wageOwner1").selectOption("spouse");
    assert(await output.isHidden());
    assert(!await field("acceptPayroll").isChecked());
    assert(!await field("acceptInstallments").isChecked());
    assert.equal(await field("applyFederal").count(),0);
    if(household) {
        await confirm();
        await field("review").click();
        assert.match(await field("error").innerText(),/Schedule SE/);
    } else {
        assert.match(await status.innerText(),/No whole-dollar/);
        await confirm();
        await field("review").click();
        assert.equal(await field("error").innerText(),"");
        const forms=page.locator("#documents details").filter({hasText:"Save S3 data"});
        assert.equal(await forms.count(),extension?1:0);
        if(extension) assert.doesNotMatch(await saveForm(page,"S3"),/f1_28\[0\]/);
        await savePrint(page,"CA",extension?9:6);
    }
    await field("socialUse").uncheck();
    assert(await field("wageRecipients").isHidden());
    assert.equal(await field("socialTax1").count(),0);
    await field("socialUse").check();
    assert.equal(await field("wageOwner1").inputValue(),"");
    assert.equal(await field("socialTax1").inputValue(),"");
    await field("clear").click();
    assert(await output.isHidden());
    assert(await field("wageRecipients").isHidden());
    assert.equal(await field("socialWages0").count(),0);
}

async function verify(page, sample) {
    const output = page.locator("#result");
    const review = page.locator("#review");
    if(await page.locator("#amtTrade").count()) {
        assert.match(await page.locator("#balances").innerText(),/Complete the minimum tax/);
        await page.locator("#amtTrade").selectOption("owned");
        await page.locator("#amtReceipts").fill("999999.99");
        await page.locator("#amtIncome").fill("8000");
        assert.match(await page.locator("#minimumTax").innerText(),/exclusion \$8,000/);
        await page.locator("#amtReceipts").fill("1000000");
        assert(await page.locator("#amtIncome").isHidden());
        assert.equal(await page.locator("#amtIncome").inputValue(),"");
        if(sample==="basis25") {
            const field=id=>page.locator("#"+id);
            await field("amtItemize").check();
            assert.equal(await field("amtReceipts").inputValue(),"");
            assert(!(await field("amtReceipts").isEditable()));
            const sources=page.locator("input[id^=amtSource]");
            const count=await sources.count();
            assert(count>=3);
            for(let i=0;i<count-1;i++) await sources.nth(i).fill(i?"0":"18000");
            assert(await field("amtIncome").isHidden());
            await sources.last().fill("981999.99");
            assert.equal(await field("amtReceipts").inputValue(),"999999.99");
            await field("amtIncome").fill("8000");
            assert.match(await field("minimumTax").innerText(),/exclusion \$8,000/);
            await sources.last().fill("982000");
            assert(await field("amtIncome").isHidden());
            assert.equal(await field("amtIncome").inputValue(),"");
            await field("amtItemize").uncheck();
            assert.equal(await field("amtReceipts").inputValue(),"");
            assert.equal(await sources.first().inputValue(),"");
        }
        await page.locator("#amtTrade").selectOption("none");
    }
    const error = page.locator("#error");
    if(["family25","ocr-family25"].includes(sample)) return verifyChildren(page);
    await answerChildren(page);
    if(sample==="ordinary25" || sample.startsWith("rental-")) return verifyRentalQbi(page,sample);
    if(sample.startsWith("direct-")) {
        const activity=page.locator("#activity");
        const text=await activity.innerText();
        const family=sample==="direct-loss25", split=sample==="direct-split25";
        assert(text.includes("Nonpassive deduction $8,000.00"));
        assert(text.includes("stop at line 4c"));
        assert(!/undefined|NaN|K-1 · cove · spouse · prior/.test(text));
        const csv=(await download(page,activity.getByRole("button",{name:"Save loss records (.csv)"}),"2025-loss-records.csv")).toString("utf8").trim().split("\r\n");
        assert(csv[0].endsWith(",NonpassiveAllowed"));
        const members=csv.filter(line=>line.includes(",Partnership,cove,"));
        assert.equal(members.length,2);
        assert(members[0].endsWith(family?",8000,0,0,0,,,8000":",8000,0,0,0,8000"));
        if(family) {
            assert(text.includes("California nonpassive deduction $7,680.00"));
            assert(text.includes("Special allowance $13,000.00"));
            assert(text.includes("net adjustment $320.00"));
            assert(members[1].endsWith(",7680,0,0,0,320,0,7680"));
            await activity.locator("select").selectOption("none");
        }
        for(const box of await page.locator("#checks input").all()) await box.check();
        const confirm=page.locator("#checks label").filter({hasText:"verified material participation"}).locator("input");
        await confirm.uncheck();
        await page.locator("#review").click();
        assert.equal(await page.locator("#documents details").count(),0);
        await confirm.check();
        await page.locator("#review").click();
        assert.equal(await error.innerText(),"");
        const bundle=await saveBundle(page,false);
        assert.equal(bundle.includes("Federal/SE-spouse-review.pdf"),family || split);
        assert.equal(bundle.includes("Federal/SE-primary-review.pdf"),!family);
        assert.equal(bundle.includes("Federal/S2-review.pdf"),split);
        assert.equal(bundle.includes("California/CA3801-review.pdf"),family);
        assert(!bundle.includes("loss-records.csv"));
        for(const region of ["US","CA"]) await savePrint(page,region);
        await confirm.uncheck();
        assert(await page.locator("#result").isHidden());
        return;
    }
    const priorCases={"state-prior25":-3000,"federal-prior25":3000,"only-ca25":-5000,"only-us25":5000};
    const expenseCases={"expense-family25":0,"expense-full25":480,"expense-excess25":200,"expense-zero25":0,"expense-turn25":480,"expense-profit25":180};
    const expense=Object.hasOwn(expenseCases,sample);
    const basisCases={"split-mixed25":0,"split-state25":-2000,"split-us25":3000,"split-higher25":-3000,"split-closing25":0};
    const separate=Object.hasOwn(basisCases,sample);
    const many=["four-loss25","five-loss25","ca-five-loss25","covered-loss25"].includes(sample);
    if(expense || many || separate || Object.hasOwn(priorCases,sample) || ["combined25","mixed25","offset25"].includes(sample)) {
        const activity=page.locator("#activity");
        const text=await activity.innerText();
        const prior=Object.hasOwn(priorCases,sample);
        const lossFile=await download(page,activity.getByRole("button",{name:"Save loss records (.csv)"}),"2025-loss-records.csv");
        const records=lossFile.toString("utf8").trim().split("\r\n");
        assert.equal(records[0],"TaxYear,Activity,Alias,Recipient,Jurisdiction,OriginalBox1Loss,OpeningBasis,Contributed,Distributed,ClosingBasis,BasisSuspended,CurrentIncome,CurrentLoss,OpeningPassive,PassiveAllowed,PassiveSuspended"+(expense?",AnnualTax,ExpenseExcess":""));
        assert(records.length>1 && records.length%2===1);
        for(const [index,row] of records.slice(1).entries()) {
            const values=row.split(",");
            assert.equal(values.length,expense?18:16);
            assert.equal(values[0],"2025");
            assert.equal(values[4],index%2?"CA":"US");
            assert.equal(+values[12]+ +values[13],+values[14]+ +values[15]);
            if(values[5]!=="") {
                const tax=Number(values[16]||0), excess=Number(values[17]||0);
                assert.equal(+values[5]+ +values[11],+values[10]+ +values[12]+tax);
                assert.equal(+values[6]+ +values[7]-values[8]+ +values[11]-tax+excess-values[12],+values[9]);
                if(expense && values[4]==="CA") {
                    assert.equal(tax,480);
                    assert.equal(excess,{"expense-profit25":300,"expense-excess25":280,"expense-zero25":480}[sample]??0);
                } else assert.equal(tax,0);
            }
        }
        if(sample==="split-mixed25") {
            assert.equal(records.length,5);
            assert.equal(records[3],"2025,Partnership,south,spouse,US,12000,7000,0,0,0,5000,0,7000,1000,4800,3200");
            assert.equal(records[4],"2025,Partnership,south,spouse,CA,12000,2000,0,0,0,10000,0,2000,1000,2250,750");
        }
        if(sample==="only-ca25") assert(records[2].endsWith(",12000,0,5000,5000,0"));
        const net=many?0:{...expenseCases,...basisCases,...priorCases,combined25:960,mixed25:320,offset25:0}[sample];
        if(expense) {
            assert(text.includes("line 18c annual tax $480.00"));
            assert(text.includes("excess nondeductible expense"));
            if(sample==="expense-family25") {
                assert(records.includes("2025,Partnership,elm,spouse,CA,12000,2000,0,0,0,10000,0,1520,0,1231,289,480,0"));
                assert(text.includes("net adjustment $0.00"));
            }
        } else if(many) {
            assert(text.includes("K-1 · bay · spouse · prior $0.00 · current loss $6,000.00 · allowed $0.00 · suspended for 2026 $6,000.00"));
            if(sample==="covered-loss25") assert(text.includes("Special allowance $14,000.00"));
            if(sample.includes("five-loss")) {
                assert(text.includes("Different outside basis"));
                assert(text.includes("California K-1 · ash · primary · prior $0.00 · allowed $0.00 · suspended for 2026 "+
                    (sample==="five-loss25"?"$0.00":"$5,000.00")));
            }
        } else if(separate) {
            assert(text.includes("Different outside basis"));
            assert(text.includes("California loss entering passive review"));
            if(net) assert(text.includes(net<0?"column B and Form 540 line 14":"column C and Form 540 line 16"));
            if(sample==="split-mixed25") {
                assert(text.includes("California K-1 · south · spouse · prior $1,000.00 · allowed $2,250.00 · suspended for 2026 $750.00"));
                assert(text.includes("suspended by basis for 2026 $10,000.00"));
            } else {
                assert(text.includes("California K-1 · north · primary · prior $0.00 · allowed"));
                assert(!text.includes("suspended for 2026 -"));
                if(sample==="split-closing25") assert(text.includes("California · opening outside basis $7,000.00 · closing outside basis $2,000.00"));
            }
        } else if(prior) {
            assert(text.includes("Different prior losses"));
            assert(text.includes(net<0?"column B and Form 540 line 14":"column C and Form 540 line 16"));
            assert(text.includes("California Rental A"));
        } else {
            assert(text.includes("net adjustment $"+net+".00"));
            assert(text.includes(sample==="combined25"?"suspended for 2026 $6,500.00":"suspended for 2026 $13,216.00"));
            if(sample!=="combined25") assert(text.includes("additional allowed losses $480.00"));
        }
        if(expense ? sample==="expense-family25" : !separate || sample==="split-mixed25") await activity.locator("select").selectOption("none");
        for(const input of await page.locator("#checks input").all()) await input.check();
        const confirmation=page.locator("#checks label").filter({hasText:many?"verified the listed prior balances":separate?"each different opening outside basis":prior?"each different prior loss":"each annual LLC tax addition"}).locator("input");
        await confirmation.uncheck();
        await page.locator("#review").click();
        assert.equal(await page.locator("#documents details").count(),0);
        await confirmation.check();
        await page.locator("#review").click();
        assert.equal(await error.innerText(),"");
        const zip=await saveBundle(page,false);
        const passive=!["expense-zero25","expense-profit25"].includes(sample);
        assert.equal(zip.includes("California/CA3801-review.pdf"),passive);
        assert.equal(zip.includes("Federal/8582-review.pdf"),passive && sample!=="only-ca25" && sample!=="split-state25");
        assert.equal(zip.includes("California/CAAdj-review.pdf"),net!==0);
        for(const region of ["US","CA"]) await savePrint(page,region);
        await confirmation.uncheck();
        assert(await page.locator("#result").isHidden());
        return;
    }
    if(sample==="annual-household25" || sample==="allocate25") return verifyServices(page,false,true,false,sample==="allocate25");
    if(sample==="service-household25") return verifyServices(page,false);
    if(sample==="withheld25" || sample==="surtaxes25") {
        const both=sample==="surtaxes25";
        const detail=await page.locator("#activity").innerText();
        assert.match(detail,/Form 8959/);
        assert(detail.includes(both?"line 25c withholding $540.00":"line 25c withholding $90.00"));
        assert.equal(detail.includes("Form 8960"),both);
        if(both) {
            assert(detail.includes("line 12 tax $950.00"));
            await page.locator("#activity select").selectOption("none");
        }
        for(const check of await page.locator("#checks input").all()) await check.check();
        const confirmation=page.locator("#checks label").filter({hasText:both?"MAGI equals":"Line 24 is included"}).locator("input");
        await confirmation.uncheck();
        await review.click();
        assert.equal(await page.locator("#documents details").count(),0);
        await confirmation.check();
        await review.click();
        assert.equal(await error.innerText(),"");
        const bundle=await saveBundle(page,false);
        assert(bundle.includes("Federal/8959-review.pdf"));
        assert.equal(bundle.includes("Federal/8960-review.pdf"),both);
        assert.equal(bundle.includes("Federal/S2-review.pdf"),both);
        await savePrint(page,"US");
        await savePrint(page,"CA");
        await confirmation.uncheck();
        assert(await output.isHidden());
        return;
    }
    if(sample.startsWith("payroll-")) return verifySocialSecurity(page,sample);
    if(["annual-due25","fee-due25"].includes(sample)) return verifyLlcPayment(page,sample);
    if(sample==="wages25") return verifyResidence(page);
    if(sample==="single25") return verifyPayments(page);
    if(sample==="installments25") return verifyTiming(page);
    if(sample==="care25") return verifyCare(page);
    if (sample === "workpay25") {
        assert.match(await page.locator("#activity").innerText(),/One tipped employer/);
        const payroll=page.locator("#checks label").filter({hasText:"FLSA"}).locator("input");
        assert.equal(await payroll.count(),1);
        for (const box of await page.locator("#checks input").all()) await box.check();
        await payroll.uncheck();
        await review.click();
        assert.equal(await page.locator("#documents details").count(),0);
        await payroll.check();
        await review.click();
        assert.equal(await error.innerText(),"");
        const lines=page.locator("#documents details").filter({hasText:"Schedule 1-A"}).locator("tr");
        const amounts=await lines.evaluateAll(rows=>Object.fromEntries(rows.map(row=>Array.from(row.cells,c=>c.textContent))));
        assert.equal(amounts["38"],"8000");
        assert.equal(amounts["13"],"6000");
        assert.equal(amounts["21"],"2000");
        assert.equal(amounts["44"],undefined);
        const packet=await savePrint(page,"US",7);
        assert(packet.includes("<"+Buffer.from("8000").toString("hex")+">"));
        await savePrint(page,"CA",13);
        assert.match(await saveForm(page,"S1A"),/8000/);
        await saveForm(page,"S1A",true);
        assert((await saveBundle(page,false)).includes("Federal/S1A-review.pdf"));
        return;
    }
    if (sample === "bank25") {
        for (const check of await page.locator("#checks input").all()) await check.check();
        await review.click();
        assert.equal(await error.innerText(), "");
        const privateName=Buffer.from("Example Bank One").toString("hex");
        assert(!(await savePrint(page,"US",6)).includes(privateName));
        const blank = await saveForm(page,"B");
        assert.match(blank,/2000/);
        assert(!blank.includes("Example Bank"));
        assert((await saveBundle(page,false)).includes("Federal/B-review.pdf"));
        await page.locator("#personal").check();
        await page.locator("#residenceMode").selectOption("same");
        await page.locator("#filingCounty").fill("Sacramento");
        const fields=await page.locator("#identity input").all();
        const values=["Test","Gray","123456789","1980-03-10","A","Writing",
            "Demo","Sample","234567890","1985-04-07","","Sales",
            "77 Example Street","","Sacramento","95814",
            "First","Child","345678901","2012-01-07","Child","Second","Child","456789012","2013-01-07","Child",
            "Example Bank One","Example Bank Two"];
        assert.equal(fields.length,values.length);
        for(const [i,field] of fields.entries()) await field.fill(values[i]);
        await review.click();
        assert.equal(await error.innerText(),"");
        for(const name of values.slice(-2)) assert((await saveForm(page,"B")).includes(name));
        const copy=await saveForm(page,"B",true);
        assert(copy.includes("/V <"+Buffer.from("Example Bank One").toString("hex")+">"));
        assert((await savePrint(page,"CA",12)).includes(privateName));
        await verifyMinimumTax(page);
        await verifyRefund(page,fields.at(-1));
        assert.equal(await page.locator("#printSets button").count(),0);
        assert(await output.isHidden());
        await page.locator("#clear").click();
        for(const field of fields) assert.equal(await field.inputValue(),"");
        assert.equal(await page.locator("#downloads button").count(),0);
        return;
    }
    if (["ca-only25", "both-itemized25", "ocr-itemized25"].includes(sample)) {
        const stateOnly = sample==="ca-only25", rentals = sample==="ocr-itemized25";
        for (const check of await page.locator("#checks input").all()) await check.check();
        if (rentals) await page.locator("#activity select").selectOption("none");
        await review.click();
        assert.equal(await error.innerText(), "");
        const zip = await saveBundle(page,false);
        assert(zip.includes("California/CAAdj-review.pdf"));
        assert.equal(zip.includes("California/A-review.pdf"),stateOnly);
        assert.equal(zip.includes("Federal/A-review.pdf"),!stateOnly);
        const order=page.locator("#printSets");
        if(stateOnly) assert.match(await order.innerText(),/Schedule A for California only/);
        assert.match(await order.innerText(),rentals ? /Includes the federal copy/ : /No federal return copy/);
        await savePrint(page,"US",rentals?10:stateOnly?2:3);
        await savePrint(page,"CA",rentals?22:stateOnly?13:12);
        assert((await saveForm(page,"A")).includes(stateOnly ? "17200" : rentals ? "43900" : "49500"));
        assert((await saveForm(page,"CAAdj")).includes(stateOnly ? "15400" : rentals ? "30100" : "32500"));
        await page.locator("#clear").click();
        assert(await output.isHidden());
        assert.equal(await page.locator("#downloads button").count(),0);
        return;
    }
    if(sample==="estimates25") {
        assert.match(await page.locator("#activity").innerText(),/FTB 3519 \$299\.25/);
        for(const check of await page.locator("#checks input").all()) await check.check();
        const federal=page.locator("#applyFederal"), california=page.locator("#applyCalifornia");
        const confirm=page.locator("#confirmApplied");
        await review.click();
        assert.match(await saveForm(page,"1040"),/3555/);
        await federal.fill("3556");
        assert(await output.isHidden());
        await review.click();
        assert.match(await error.innerText(),/through 3555/);
        await federal.fill("1000");
        await california.fill("500");
        await review.click();
        assert.match(await error.innerText(),/Confirm how much/);
        await confirm.check();
        await review.click();
        const combined=await savePrint(page,"CA",6);
        assert((await savePrint(page,"US",2)).includes("<"+Buffer.from("2555").toString("hex")+">"));
        assert(!combined.includes("<"+Buffer.from("2555").toString("hex")+">"));
        assert(combined.includes("<"+Buffer.from("1656").toString("hex")+">"));
        const bundle=await saveBundle(page,false);
        for(const n of ["2555","1656"]) assert(bundle.includes("/V <"+Buffer.from(n).toString("hex")+">"));
        assert.match(await saveForm(page,"CA540"),/1656/);
        const interest=page.locator("#caInterest"), verified=page.locator("#caInterestVerified");
        for(const invalid of ["-1","5.01","100000000","1e3"]) {
            await interest.fill(invalid);
            await review.click();
            assert.match(await error.innerText(),/whole dollars.*line 112/);
            assert(await output.isHidden());
        }
        await interest.fill("127");
        assert(!(await confirm.isChecked()));
        await confirm.check();
        await review.click();
        assert.match(await error.innerText(),/Verify.*line 112/);
        await verified.check();
        await review.click();
        assert.equal(await error.innerText(),"");
        assert.match(await page.locator("#downloads").innerText(),/\$127\.00 charges · \$1,529\.00 refund/);
        assert.match(await saveForm(page,"CA540"),/1529/);
        assert.match(await saveForm(page,"1040"),/2555/);
        const card=page.locator('#payments [data-form="CA540"]');
        assert.equal(await card.count(),0);
        await interest.fill("1700");
        assert(!(await verified.isChecked()));
        assert(!(await confirm.isChecked()));
        assert(await output.isHidden());
        await verified.check();
        await confirm.check();
        await review.click();
        assert.equal(await error.innerText(),"");
        assert.match(await card.locator("summary").innerText(),/Line 114 · \$44\.00 due/);
        assert.match(await page.locator("#payments").innerText(),/includes the \$1,700\.00/);
        assert.match(await page.locator("#downloads").innerText(),/\$44\.00 due/);
        const paid=await saveForm(page,"CA540");
        assert(paid.includes("540_form_5003") && paid.includes("540_form_5006") && !paid.includes("540_form_5007"));
        await california.fill("2156");
        assert(!(await verified.isChecked()));
        assert.equal(await card.count(),0);
        assert(!(await confirm.isChecked()));
        assert(await output.isHidden());
        await page.locator("#clear").click();
        assert.equal(await federal.inputValue(),"");
        assert.equal(await california.inputValue(),"");
        assert.equal(await interest.inputValue(),"");
        assert(!(await verified.isChecked()));
        assert.equal(await page.locator("#downloads button").count(),0);
        return;
    }
    const choice = page.locator("#activity select");
    const description = page.locator("#activity input");
    const electing=sample==="election25";
    const business = sample === "books25" || electing;
    const checks = await page.locator("#checks input").all();
    assert(checks.length > 4);
    await review.click();
    assert(await output.isHidden());
    for (const box of checks) await box.check();
    await review.click();
    assert.match(await error.innerText(), business ? /Answer Form 1065 Schedule B/ : /Answer Schedule E/);
    await choice.selectOption("no");
    if (sample === "improvements25") {
        const ledger = await download(page, page.getByRole("button",{name:"Save rental depreciation records (.csv)"}),
            "2025-rental-depreciation.csv");
        const rows = ledger.toString().trim().split("\r\n");
        assert.equal(rows.length, 7);
        assert.equal(rows[3], "loft,Building,2021,10,99000,sl,11550,3600,15150,83850");
        assert.equal(rows[4], "loft,Improvement 1,2022,7,33000,table,2950,1200,4150,28850");
        assert.equal(rows[6], "loft,New improvement 2,2025,10,13200,sl,0,100,100,13100");
        await review.click();
        assert.match(await error.innerText(), /line 19/);
        await description.fill("Association dues");
    }
    await review.click();
    assert.match(await output.innerText(), /outstanding information returns/);
    await choice.selectOption("yes");
    assert(await output.isHidden());
    await review.click();
    assert.equal(await error.innerText(), "");
    assert(await output.isVisible());
    const redactedZip=await saveBundle(page,business);
    if(business) {
        const box=page.locator("#printSets");
        assert.match(await box.innerText(),/Both sets include every member/);
        assert.match(await box.innerText(),/Each Statement A follows its K-1/);
        for(const region of ["US","CA"]) {
            const blank=await savePrint(page,region,region==="US"?12:16,true);
            for(const id of ["123456789","234567890","12-3456780","123456780","Test LLC"])
                assert(!blank.includes(Buffer.from(id).toString("hex")));
        }
    } else {
        await savePrint(page,"US",sample==="improvements25"?21:undefined);
        await savePrint(page,"CA",sample==="improvements25"?27:undefined);
        if(sample==="prior25") {
            assert.match(await page.locator("#printSets").innerText(),/3801 sides 1 and 2/);
            assert.equal(await page.locator("#lossExceptions input").count(),0);
        }
    }
    const sampleId=Buffer.from("123456789").toString("hex");
    assert(!redactedZip.includes("/V <"+sampleId+">"));
    const copy=await saveForm(page,business?"1065":"1040",true);
    assert(!copy.includes("/V <"+sampleId+">"));
    if (business) {
        assert.match(await page.locator("#activity").innerText(), /Closing cash \$26,800/);
        assert.match(await output.textContent(), /16b · Yes/);
        assert.equal(await page.locator("#memberDownloads button").count(),0);
        const redacted = await saveForm(page, "1065");
        assert.match(redacted, /26800/);
        assert.doesNotMatch(redacted, /Test LLC|123456780|12-3456780/);
        await page.locator("#scheduleBMode").selectOption("include");
        assert(await output.isHidden());
        await review.click();
        assert.match(await error.innerText(),/question 3a/);
        const schedule=page.locator("#scheduleBChecks");
        await page.locator("#scheduleBScope").selectOption("verified");
        for(const select of await schedule.locator("select[id^=b]").all())
            await select.selectOption((await select.getAttribute("id"))==="b4"?"yes":"no");
        await page.locator("#auditAuthority").selectOption("verified");
        await review.click();
        assert.equal(await error.innerText(),"");
        const reviewed=await saveForm(page,"1065");
        assert.match(reviewed,/c2_6\[0\]/);
        assert.match(reviewed,/c4_6\[1\]/);
        assert.doesNotMatch(reviewed,/f4_10|c5_2\[0\]/);
        assert.equal(await page.locator("#k3Route").inputValue(),"manual");
        assert(await page.locator("#k3Scope").isHidden());
        if(!electing) {
            const draft=page.getByRole("button",{name:"Save K-3 notice draft · alpha"});
            await page.locator("#k3Route").selectOption("small");
            await review.click();
            assert.match(await error.innerText(),/request cutoff/);
            await page.locator("#k3Scope").check();
            await page.locator("#k3Cutoff").check();
            await page.locator("#b4").selectOption("no");
            assert(!await page.locator("#k3Cutoff").isChecked());
            await review.click();
            assert.match(await error.innerText(),/question 4/);
            await page.locator("#b4").selectOption("yes");
            await page.locator("#k3Scope").check();
            await page.locator("#k3Cutoff").check();
            for(const [value,reason] of [["early",/on or before/],["late",/within one month/]]) {
                await page.locator("#k3Request0").selectOption(value);
                assert(await page.locator("#k3Delivery0").isHidden());
                await review.click();
                assert.match(await error.innerText(),reason);
                assert.equal(await draft.count(),0);
            }
            for(const i of [0,1]) {
                await page.locator("#k3Request"+i).selectOption("none");
                await page.locator("#k3Delivery"+i).selectOption(i?"sent":"attach");
            }
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.match(await saveForm(page,"1065"),/c5_2\[0\]/);
            const blank=await download(page,draft,"2025-K3Notice-01-review.pdf");
            assert(blank.includes(Buffer.from("____").toString("hex")));
            assert(!blank.includes(Buffer.from("Partner One").toString("hex")));
            await page.locator("#k3Request1").selectOption("early");
            assert(await output.isHidden());
            await page.locator("#k3Request1").selectOption("none");
            assert.equal(await page.locator("#k3Delivery1").inputValue(),"");
            await page.locator("#k3Delivery1").selectOption("sent");
        }
        await page.locator("#b33").selectOption("yes");
        await review.click();
        assert.match(await error.innerText(),/Schedule B-2/);
        if(electing) {
            const fields=await page.locator("#electOut select").all();
            assert.equal(fields.length,4);
            for(const field of fields) await field.selectOption("verified");
            await page.locator("#llcApplied").fill("100");
            await review.click();
            assert.match(await error.innerText(),/overpayment/);
            await page.locator("#llcConfirmed").check();
            await review.click();
            assert.equal(await error.innerText(),"");
            const roster=await saveForm(page,"B2");
            assert.doesNotMatch(roster,/Partner One|123-45-6789/);
            assert.match(await output.innerText(),/Refund \$150\.00/);
        } else {
            await page.locator("#b33").selectOption("no");
            await page.locator("#auditAuthority").selectOption("verified");
        }
        await page.locator("#caMode").selectOption("review");
        await review.click();
        assert.match(await error.innerText(),/California scope/);
        await page.locator("#caScope").selectOption("verified");
        for(const box of await page.locator("#californiaQuestions select[id]").all()) {
            const id=await box.getAttribute("id");
            if(id==="caMode"||id==="caScope") continue;
            await box.selectOption(["caN","caEE","caR","caGG1","caKK1"].includes(id)?"yes":"no");
        }
        await page.locator("#californiaQuestions select:not([id])").selectOption("verified");
        await page.locator("#caReported").fill("2024-06-01");
        await page.locator("#caRemitted").fill("800.7");
        await review.click();
        assert.match(await error.innerText(),/remittance/);
        await page.locator("#caRemitted").fill("800.07");
        if(electing) {
            await page.locator("#familyFirst").selectOption("0");
            await page.locator("#familySecond").selectOption("1");
            await page.locator("#addFamily").click();
            assert(await output.isHidden());
            assert.equal(((await page.locator("#familyOwnership").innerText()).match(/100%/g)||[]).length,2);
            await review.click();
            assert.match(await error.innerText(),/family roster/);
            await page.locator("#familyConfirmed").check();
            await review.click();
            assert.match(await error.innerText(),/question AA/);
            await page.locator("#caAA").selectOption("yes");
            await review.click();
            assert.equal(await error.innerText(),"");
            const redactedB1=await saveForm(page,"B1");
            assert.doesNotMatch(redactedB1,/Partner One|123-45-6789/);
        }
        await page.locator("#personal").check();
        assert(await output.isHidden());
        const inputs = await page.locator("#identity input:visible, #identity select:visible").all();
        const values = [
            "Test LLC","123 Demo","Fresno","93701","123456780","202500001234","Retail","Household goods",
            "455210","455210","2021-04-07","2022-06-08","cash",
            "Partner One","1 Demo","Fresno","93701","123456789","manager","USA",
            "Partner Two","2 Demo","Fresno","93701","234567890","otherMember",
            ...(electing ? ["USA"] : ["Sam","Lake","123 Demo","Fresno","93701","5595550100"]), "Example Consulting"
        ];
        assert.equal(inputs.length, values.length);
        for (const [i, input] of inputs.entries()) {
            if (await input.evaluate(e => e.tagName === "SELECT")) await input.selectOption(values[i]);
            else await input.fill(values[i]);
        }
        assert.equal(await page.locator("#codeActivities option").count(),405);
        assert.equal(await page.locator("#caCodeActivities option").count(),399);
        const code=page.locator('[list="codeActivities"]'), ca=page.locator('[list="caCodeActivities"]');
        await code.fill("541611");
        await review.click();
        assert.match(await error.innerText(),/1065 activity code/);
        assert(await output.isHidden());
        await code.fill("455210");
        await ca.fill("456130");
        await review.click();
        assert.match(await error.innerText(),/568 activity code/);
        assert(await output.isHidden());
        await ca.fill("455210");
        assert.match(await page.locator("#caCodeHint").innerText(),/Warehouse Clubs/);
        await review.click();
        assert.equal(await error.innerText(), "");
        const signerPhone=page.locator("#signer input[type=tel]");
        const signerMail=page.locator("#signer input[type=email]");
        await signerPhone.fill("111");
        await review.click();
        assert.match(await error.innerText(),/authorized California signer/);
        await signerPhone.fill("5595550101");
        await signerMail.fill("bad-email");
        await review.click();
        assert.match(await error.innerText(),/signer email/);
        await signerMail.fill("north@example.org");
        await review.click();
        assert.equal(await error.innerText(),"");
        assert(!((await page.locator("#documents").innerText()).includes("north@example.org")));
        const identified = await saveForm(page, "1065");
        assert.doesNotMatch(identified,/5595550101|north@example.org/);
        assert.match(identified, /Test LLC/);
        const state=await saveForm(page,"CA568");
        assert.match(state,/Example Consulting/);
        assert.match(state,/north@example.org/);
        assert.match(state,/5595550101/);
        assert.match(state,/06\/01\/2024/);
        if(electing) {
            assert.doesNotMatch(identified,/5595550100|f4_10/);
            assert.match(identified,/c4_6\[0\]/);
            const roster=await saveForm(page,"B2");
            assert.match(roster,/123-45-6789/);
            assert.match(roster,/234-56-7890/);
            assert.match(roster,/Partner Two/);
            const notices=page.locator("#electionNotices");
            await notices.locator("summary").click();
            const action=notices.locator("button"), boxes=notices.locator("input"), choose=notices.locator("select");
            assert(await action.isDisabled());
            await choose.selectOption("0");
            await boxes.first().check();
            assert(await action.isDisabled());
            await boxes.last().check();
            await choose.selectOption("1");
            assert(await action.isDisabled() && !(await boxes.first().isChecked()));
            await boxes.first().check();
            await boxes.last().check();
            const note=await download(page,action,"2025-B2Notice-02.pdf");
            for(const word of ["Partner Two","elected out","6221(b)"]) assert(note.includes(Buffer.from(word).toString("hex")));
            for(const word of ["Partner One","234567890","123-45-6789","north@example.org"])
                assert(!note.includes(Buffer.from(word).toString("hex")));
            assert(await action.isDisabled() && await choose.inputValue()==="");
        } else {
            assert.match(identified, /5595550100/);
            assert.match(identified, /Sam/);
        }
        assert.match(identified, /12-3456780/);
        assert.doesNotMatch(identified, /123-?45-?6789|234-?56-?7890/);
        const member=await saveForm(page,"K1-01",true);
        assert(member.includes("/V <"+sampleId+">"));
        assert(!member.includes("/V <"+Buffer.from("234567890").toString("hex")+">"));
        assert.equal(await page.locator("#electionNotices").count(),electing?1:0);
        const identifiedZip=await saveBundle(page,true);
        if(sample==="books25") await verifyOriginals(page,true,true);
        assert(identifiedZip.includes("/V <"+sampleId+">"));
        assert.equal(identifiedZip.includes("B2-review.pdf"),electing);
        const order=page.locator("#printSets");
        const federal=await savePrint(page,"US",electing?13:12,true);
        const statePrint=await savePrint(page,"CA",16,true);
        const items=await order.locator("li").allTextContents();
        assert.deepEqual(items.slice(1,5),["Page 7 · Schedule K-1 (1065) · member 1","Page 8 · Statement A · member 1",
            "Page 9 · Schedule K-1 (1065) · member 2","Page 10 · Statement A · member 2"]);
        assert.equal(items.some(text=>text.includes("Schedule B-2")),electing);
        assert.match(items.at(-1),/Page 16 .*line 21/);
        for(const id of ["123456789","234567890"]) {
            assert(federal.includes(Buffer.from(id).toString("hex")));
            assert(statePrint.includes(Buffer.from(id).toString("hex")));
        }
        const copies=page.locator("#memberDownloads button");
        assert.equal(await copies.count(),2);
        for (const [i,ssn] of ["123456789","234567890"].entries()) {
            const n="0"+(i+1), id=Buffer.from(ssn).toString("hex");
            const zip=await download(page,copies.nth(i),"2025-member-"+n+"-review.zip");
            assert.equal(zip.readUInt16LE(zip.length-12),electing?5:6);
            for(const heading of ["Federal/K1Guide-","California/CAK1Guide-"]) {
                assert(zip.includes(heading+n+"-review.pdf"));
                assert(!zip.includes(heading+(i?"01":"02")+"-review.pdf"));
            }
            assert.equal(zip.includes("Federal/K3Notice-"+n+"-review.pdf"),!electing);
            if(!electing) {
                const button=page.getByRole("button",{name:"Save K-3 notice draft · "+(i?"beta":"alpha")});
                const note=await download(page,button,"2025-K3Notice-"+n+"-review.pdf");
                assert(zip.includes(note));
                assert(note.includes(Buffer.from(i?"Partner Two":"Partner One").toString("hex")));
                assert(!note.includes(Buffer.from(i?"Partner One":"Partner Two").toString("hex")));
                assert(!note.includes(id));
            }
            for(const token of ["Federal/K1-"+n,"California/CAK1-"+n,"Federal/StatementA-"+n])
                assert(zip.includes(token+"-review.pdf"));
            assert(zip.includes("/V <"+id+">"));
            assert(!zip.includes(Buffer.from(i?"123456789":"234567890").toString("hex")));
            assert(!zip.includes("ScheduleK-20c") && !zip.includes("B2-review") && !zip.includes("Start.html"));
        }
        if(!electing) {
            const field=id=>page.locator("#"+id);
            assert.match(await field("paperReview").innerText(),/item N/);
            assert.match(await field("paperReview").innerText(),/item J/);
            await field("zero704").check();
            assert(await output.isHidden());
            await field("activityMode").selectOption("direct");
            assert(await output.isHidden());
            assert(await field("grossComparison").isHidden());
            assert.equal(await field("activityGross0").inputValue(),"18000");
            assert.equal(await field("activityGross1").inputValue(),"12000");
            await review.click();
            assert.match(await error.innerText(),/Verify the code AJ/);
            await field("activityVerified").check();
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.doesNotMatch(await field("paperReview").innerText(),/item N|item J/);
            const names=await order.locator("li").allTextContents();
            assert.equal(names[3],"Page 9 · Code AJ · member 1");
            assert.equal(names[6],"Page 12 · Code AJ · member 2");
            assert(names.includes("Page 15 · Schedule K · code AJ totals"));
            await savePrint(page,"US",15,true);
            const activityZip=await download(page,copies.first(),"2025-member-01-review.zip");
            assert(activityZip.includes("Federal/ActivityAJ-01-review.pdf"));
            assert(!activityZip.includes("ActivityAJ-02") && !activityZip.includes("ScheduleK-AJ"));
            await field("activityMode").selectOption("entered");
            assert(!(await field("activityVerified").isChecked()));
            await field("activityGross0").fill("17000");
            await field("activityGross1").fill("13000");
            assert(await field("activityVerified").isDisabled());
            await field("activityGross0").fill("18000");
            await field("activityGross1").fill("12000");
            await field("activityVerified").check();
            await review.click();
            assert.equal(await error.innerText(),"");
            await field("activityGross1").fill("12001");
            assert(await output.isHidden());
            assert(await field("activityVerified").isDisabled());
            assert(!(await field("activityVerified").isChecked()));
            await field("activityMode").selectOption("direct");
            await field("activityVerified").check();
            await field("receiptMode").selectOption("direct");
            assert(await output.isHidden());
            assert.equal(await field("receiptShare0").inputValue(),"18000.00");
            assert.equal(await field("receiptShare1").inputValue(),"12000.00");
            await review.click();
            assert.match(await error.innerText(),/Confirm the California member receipts/);
            await field("receiptVerified").check();
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.equal((await saveForm(page,"CAK1-01")).match(/See attached/g).length,2);
            await savePrint(page,"CA",18,true);
            const all=await download(page,page.locator("#downloads button"),"2025-LLC-review.zip");
            const one=await download(page,copies.first(),"2025-member-01-review.zip");
            for(const n of ["01","02"]) {
                const name="California/CAReceipts-"+n+"-review.pdf";
                assert(all.includes(name));
                assert.equal(one.includes(name),n==="01");
            }
            assert(!one.includes(Buffer.from("234567890").toString("hex")));
            assert.match(await field("paperReview").innerText(),/item K3/);
            const sheets=field("supportingSheets");
            assert(await field("preparedReturns").locator("button").isDisabled());
            assert.match(await field("preparedReturns").innerText(),/outstanding/);
            await sheets.locator("summary").click();
            await sheets.locator("select").selectOption("1065");
            assert(await sheets.locator("button").isDisabled());
            assert.match(await sheets.innerText(),/outstanding/);
            await page.locator("#centerQuestion select").selectOption("electronic");
            await field("reviewObligations").check();
            const partners=page.locator("#obligations > div > fieldset");
            const partner=partners.first();
            await partner.locator("select").first().selectOption("yes");
            await partner.locator("select").nth(1).selectOption("yes");
            await partners.nth(1).locator("select").first().selectOption("no");
            await partners.nth(1).locator("select").nth(1).selectOption("no");
            const loan=partner.locator("fieldset").first();
            await loan.locator("select").first().selectOption("member");
            await loan.locator("select").last().selectOption("guarantee");
            await loan.locator("input").first().fill("Note A");
            await loan.locator("input").last().fill("480");
            await review.click();
            assert.match(await error.innerText(),/Confirm the federal payment/);
            await field("verifyObligations").check();
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.match(await saveForm(page,"K1-01"),/X\*/);
            assert.doesNotMatch(await saveForm(page,"K1-02"),/X\*/);
            assert.match(await saveForm(page,"CAK1-01"),/1045B CB/);
            assert.doesNotMatch(await saveForm(page,"CAK1-02"),/1045B CB/);
            assert(!/item K3/.test(await field("paperReview").innerText()));
            const item=await download(page,copies.first(),"2025-member-01-review.zip");
            assert(item.includes("Federal/ObligationX-01-review.pdf"));
            assert(!item.includes(Buffer.from("north@example.org").toString("hex")));
            assert(!item.includes("ObligationX-02"));
            await verifyPaperK1(page);
            await verifyPrepared(page,true);
            await sheets.locator("summary").click();
            const target=sheets.locator("select"), approve=sheets.locator("input"), final=sheets.locator("button");
            assert.equal(await target.inputValue(),"");
            await target.selectOption("1065");
            assert(!(await approve.first().isDisabled()),await field("paperReview").innerText());
            await approve.first().check();
            assert(await final.isDisabled());
            await approve.last().check();
            await target.selectOption("K1-01");
            assert(await final.isDisabled() && !(await approve.first().isChecked()));
            await approve.first().check();
            await approve.last().check();
            const attachments=await download(page,final,"2025-K1-01-statements.zip");
            assert(attachments.includes("Federal/StatementA-01.pdf") && attachments.includes("California/CAReceipts-01.pdf"));
            assert(!attachments.includes("-review.pdf") && !attachments.includes("-02.pdf"));
            assert(!attachments.includes(Buffer.from("234567890").toString("hex")));
            assert(await final.isDisabled());
            await partner.getByText("Add obligation",{exact:true}).click();
            assert.equal(await sheets.count(),0);
            assert.equal(await field("preparedReturns").count(),0);
            assert(await output.isHidden());
            assert(!await field("verifyObligations").isChecked());
            await partner.getByText("Remove obligation",{exact:true}).last().click();
            await field("reviewObligations").uncheck();
            assert.equal(await partner.locator("fieldset").count(),0);
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.doesNotMatch(await saveForm(page,"K1-01"),/X\*/);
            await field("receiptMode").selectOption("entered");
            assert(await output.isHidden());
            assert(!(await field("receiptVerified").isChecked()));
            await field("receiptShare0").fill("18000");
            await field("receiptShare1").fill("12000");
            await field("receiptVerified").check();
            await field("receiptShare1").fill("12000.01");
            assert(!(await field("receiptVerified").isChecked()));
            assert(await field("receiptVerified").isDisabled());
            await review.click();
            assert(await output.isHidden());
        }
        if(electing) {
            const b1=await saveForm(page,"B1");
            assert.match(b1,/Partner Two/);
            const extra=page.locator("#identity fieldset").filter({hasText:"Schedule B-1 · beta"});
            assert.equal(await extra.locator("input").inputValue(),"USA");
            await page.locator("#familyOwnership button").click();
            assert(await output.isHidden());
            assert.equal(await extra.count(),0);
            assert(!(await page.locator("#familyConfirmed").isChecked()));
            await review.click();
            assert.match(await error.innerText(),/question AA/);
            await page.locator("#caAA").selectOption("no");
            await review.click();
            assert.equal(await error.innerText(),"");
            assert.doesNotMatch(await saveForm(page,"B1"),/Partner Two/);
            await page.locator("#llcApplied").fill("25");
            assert(!(await page.locator("#llcConfirmed").isChecked()));
            assert(await output.isHidden());
        }
        if(electing) {
            await page.locator("#llcApplied").fill("");
            const date=page.locator("#llcFilingDate");
            await date.fill("2026-09-15");
            assert.equal(await page.locator("#b4").inputValue(),"");
            assert.equal(await page.locator("#b33").inputValue(),"");
            assert.match(await page.locator("#llcDeadlines").innerText(),/Do not elect/);
            await page.locator("#llcExtended").check();
            assert.match(await page.locator("#llcDeadlines").innerText(),/delivery by 2026-09-15/);
            await date.fill("2026-09-16");
            await page.locator("#b4").selectOption("no");
            await page.locator("#b33").selectOption("yes");
            for(const field of await page.locator("#electOut select").all()) await field.selectOption("verified");
            await review.click();
            assert.match(await error.innerText(),/Schedule B-2 needs a timely return/);
            assert(await output.isHidden());
        }
        await page.locator("#b33").selectOption(electing?"no":"yes");
        assert(await page.locator("#representative input").evaluateAll(list=>list.every(x=>!x.value)));
        assert(await page.locator("#electOut select").evaluateAll(list=>list.every(x=>!x.value)));
    } else if (sample === "basis25") {
        const text = await page.locator("#activity").innerText();
        assert.match(text, /Loss entering passive review \$7,000\.00 .*suspended by basis for 2026 \$5,000\.00/);
        assert.match(text, /south · spouse · prior \$1,000\.00 .*current loss \$7,000\.00 .*allowed \$4,800\.00 .*suspended for 2026 \$3,200\.00/);
        for (const form of ["8582", "CA3801"]) {
            const data = await saveForm(page, form);
            assert.match(data, /3200/);
            assert.match(data, /Sch E 28B/);
        }
    } else if (sample === "prior25") {
        const reviewText = await page.locator("#activity").innerText();
        assert.match(reviewText, /loft · prior \$13,000\.00 .*allowed \$4,750\.00 .*suspended for 2026 \$8,250\.00/);
        assert.match(reviewText, /north · primary · prior \$18,000\.00 .*allowed \$12,000\.00 .*suspended for 2026 \$6,000\.00/);
        for (const form of ["8582", "CA3801"]) {
            const data = await saveForm(page, form);
            assert.match(data, /39000/);
            assert.match(data, /Sch E 28A/);
        }
    } else {
        const rental = await saveForm(page, "E");
        assert.match(rental, /Association dues/);
        assert.match(rental, /24950/);
    }
    if(sample==="basis25") {
        await page.locator("#personal").check();
        await page.locator("#residenceMode").selectOption("same");
        await page.locator("#filingCounty").fill("Sacramento");
        const fields=await page.locator("#identity input").all();
        const identity=["Test","García","123456789","1980-03-10","A","Writing",
            "Demo","Sample","234567890","1985-04-07","","Sales",
            "77 Example <A>","","Sacramento","95814",
            "1 Test Street, Fresno CA 93701","1","","2 Test Street, Fresno CA 93701","2","",
            "Example LLC","123456780","","Other LLC","123456781","Private South"];
        assert.equal(fields.length,identity.length);
        for (const [i,input] of fields.entries()) await input.fill(identity[i]);
        const filings=page.locator("#memberFiling select");
        assert.equal(await filings.count(),2);
        for(const choice of await filings.all()) await choice.selectOption("filed");
        const names=page.getByLabel("Short activity name if needed");
        assert.equal(await names.count(),4);
        await names.last().fill("123-45-6789");
        await review.click();
        assert.match(await error.innerText(),/short activity name/);
        assert(await output.isHidden());
        await names.last().fill("Example LLC");
        await review.click();
        assert.match(await error.innerText(),/distinct short/);
        await names.last().fill("Private South");
        await review.click();
        assert.equal(await error.innerText(),"");
        for(const form of ["8582","CA3801"]) {
            const namesData=await saveForm(page,form);
            assert.match(namesData,/Private South/);
            assert.match(namesData,/1 Test Street/);
            assert.doesNotMatch(namesData,/Other LLC|123456781/);
            const pdf=await saveForm(page,form,true);
            assert(pdf.includes("/V <"+Buffer.from("Private South").toString("hex")+">"));
        }
        const lossSave=page.getByRole("button",{name:"Save loss records (.csv)"});
        const privateRecords=await download(page,lossSave,"2025-loss-records.csv");
        assert.doesNotMatch(privateRecords.toString("utf8"),/Other LLC|Private South|Test Street|Example LLC|12345678/);
        assert.match(privateRecords.toString("utf8"),/Partnership,south,spouse,US,12000/);
        const fullSchedule=await saveForm(page,"E");
        assert.match(fullSchedule,/Other LLC/);
        assert.doesNotMatch(fullSchedule,/Private South/);
        const primary=await saveForm(page,"1040",true);
        assert(primary.includes("/V <"+sampleId+">"));
        assert(primary.includes("/V <feff004700610072006300ed0061>"));
        assert(primary.includes("Garc&#237;a"));
        assert(primary.includes("77 Example &#60;A&#62;"));
        const joint=await saveBundle(page,false);
        assert(joint.includes("/V <"+sampleId+">"));
        await names.last().fill("Private West");
        assert(await output.isHidden());
        assert.equal(await page.locator("#downloads button").count(),0);
        await page.locator("#personal").uncheck();
        await review.click();
        assert.equal(await error.innerText(),"");
        for(const form of ["8582","CA3801"]) {
            const redacted=await saveForm(page,form);
            assert.match(redacted,/Sch E 28B/);
            assert.doesNotMatch(redacted,/Private South|Private West|Test Street|Example LLC/);
        }
        assert.deepEqual(await download(page,lossSave,"2025-loss-records.csv"),privateRecords);
        await page.locator("#personal").check();
        assert(await filings.evaluateAll(items=>items.every(x=>!x.value)));
        await fields[1].fill("Sample");
        assert(await output.isHidden());
        assert.equal(await page.locator("#downloads button").count(),0);
    }
    await page.locator("#clear").click();
    assert(await output.isHidden());
    assert(await page.locator("#signer input,#obligations input:not([type=checkbox])").evaluateAll(items=>items.every(x=>!x.value)));
    assert.equal(await page.locator("#originals").textContent(), "");
    assert.equal(await page.locator("#printSets").textContent(), "");
    assert.equal(await page.locator("#documents").textContent(), "");
    assert.equal(await page.locator("#downloads").textContent(), "");
    assert.equal(await page.locator("#pdfError").textContent(), "");
    assert.equal(await choice.inputValue(), "");
    if (business) {
        assert(!(await page.locator("#zero704").isChecked()));
        assert.equal(await page.locator("#activityMode").inputValue(),"separate");
        assert.equal(await page.locator("#activityGross0").inputValue(),"");
        assert(!(await page.locator("#activityVerified").isChecked()));
        assert.equal(await page.locator("#receiptMode").inputValue(),"separate");
        assert.equal(await page.locator("#receiptShare0").inputValue(),"");
        assert.equal(await page.locator("#scheduleBMode").inputValue(),"manual");
        assert(await page.locator("#scheduleBChecks").isHidden());
        assert.equal(await page.locator("#b33").inputValue(),"");
        assert.equal(await page.locator("#k3Route").inputValue(),"manual");
        assert(await page.locator("#k3Scope").isHidden());
        assert.equal(await page.locator("#k3Request1").inputValue(),"");
        assert.equal(await page.locator("#familyOwnership").textContent(),"");
        assert.equal(await page.locator("#familyFirst").inputValue(),"");
        assert.equal(await page.locator("#caMode").inputValue(),"manual");
        assert.equal(await page.locator("#caRemitted").inputValue(),"");
        if(electing) assert.equal(await page.locator("#llcApplied").inputValue(),"");
    }
    if (sample === "improvements25") assert.equal(await description.inputValue(), "");
    assert(await page.locator("#identity input").evaluateAll(items => items.every(x => !x.value)));
    assert.equal(await page.locator("input:checked").count(), 0);
}

async function verifyCare(page) {
    const review=page.locator("#review"), output=page.locator("#result");
    for(const item of await page.locator("#checks input").all()) await item.check();
    await page.locator("#applyFederal").fill("3600");
    await page.locator("#confirmApplied").check();
    await page.locator("#careUse").check();
    await review.click();
    assert.match(await page.locator("#error").innerText(),/recipient/);
    await page.locator("#wageOwner0").selectOption("primary");
    await page.locator("#wageOwner1").selectOption("spouse");
    // Changing the shared recipient requires a new payroll and payment review.
    for(const id of ["acceptPayroll","acceptInstallments"]) {
        assert(!await page.locator("#"+id).isChecked());
        await page.locator("#"+id).check();
    }
    await page.locator("#careBenefits").fill("1000");
    await page.locator("#carePlan").fill("5000");
    for(const i of [0,1]) {
        await page.locator("#careChild"+i).check();
        await page.locator("#carePaid"+i).fill(i?"2000":"7000");
        await page.locator("#careCovered"+i).fill(i?"0":"1000");
        await page.locator("#careProvider"+i).fill(i?"3501":"5500");
    }
    await review.click();
    assert.match(await page.locator("#error").innerText(),/Provider payments/);
    await page.locator("#careProvider1").fill("3500");
    assert.match(await page.locator("#balances").innerText(),/4,854.*1,524/);
    assert.equal(await page.locator("#applyFederal").inputValue(),"");
    assert(!(await page.locator("#acceptCare").isChecked()));
    await page.locator("#acceptCare").check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert(!(await saveForm(page,"2441")).includes("Example Center"));
    await page.locator("#personal").check();
    await page.locator("#residenceMode").selectOption("same");
    await page.locator("#filingCounty").fill("Sacramento");
    const fields=await page.locator("#identity input").all();
    const values=["Test","Gray","123456789","1980-03-10","A","Writing",
        "Demo","Sample","234567890","1985-04-07","","Sales",
        "77 Example Street","","Sacramento","95814",
        "First","Child","345678901","2015-01-07","Child","Second","Child","456789012","2016-01-07","Child",
        "Example Center 1","123456781","1 Cedar St","Fresno","93701","5595550123",
        "Example Center 2","234567892","2 Cedar St","Fresno","93701","5595550124"];
    assert.equal(fields.length,values.length);
    for(const [i,field] of fields.entries()) await field.fill(values[i]);
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.match(await saveForm(page,"2441"),/12-3456781/);
    assert.match(await saveForm(page,"CA3506"),/234567892/);
    await saveForm(page,"2441",true);
    await saveForm(page,"CA3506",true);
    await savePrint(page,"US",7);
    await savePrint(page,"CA",19);
    assert((await saveBundle(page,false)).includes("California/CA3506-review.pdf"));
    const provider=await page.locator("#careIdentity input[type=password]").first().elementHandle();
    await page.locator("#careBenefits").fill("5001");
    assert(await output.isHidden());
    assert.equal(await provider.evaluate(e=>e.value),"");
    await review.click();
    assert.match(await page.locator("#error").innerText(),/taxable/);
    // Correct the benefits, then reduce the California credit with an ISO.
    // Check the revised documents, not only the standalone worksheets.
    await page.locator("#personal").uncheck();
    await page.locator("#careBenefits").fill("1000");
    await page.locator("#amtOptions").check();
    await page.locator("#amtPrice1").fill("10");
    await page.locator("#amtValue1").fill("49");
    await page.locator("#amtShares1").fill("1000");
    assert.match(await page.locator("#balances").innerText(),/4,854.*1,427/);
    assert.match(await page.locator("#dependentCare").innerText(),/California .*243/);
    await page.locator("#acceptMinimum").check();
    await page.locator("#acceptCare").check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.match(await saveForm(page,"CAP"),/243/);
    assert.match(await saveForm(page,"CA540"),/1427/);
    await savePrint(page,"CA",19);
    await page.locator("#clear").click();
    assert.equal(await page.locator("#careIdentity input").count(),0);
    assert.equal(await page.locator("#careBenefits").count(),0);
    assert.match(await page.locator("#balances").innerText(),/3,854.*1,184/);
    assert.equal(await page.locator("#downloads button").count(),0);
}

async function verifyMinimumTax(page) {
    const review=page.locator("#review"), consent=page.locator("#acceptMinimum");
    await page.locator("#applyFederal").fill("7000");
    await page.locator("#confirmApplied").check();
    await page.locator("#amtOptions").check();
    assert(await page.locator("#result").isHidden());
    assert.equal(await page.locator("#applyFederal").count(),0);
    await review.click();
    assert.match(await page.locator("#error").innerText(),/box 3/);
    await page.locator("#amtPrice1").fill("1.00");
    await page.locator("#amtValue1").fill("101.00");
    await page.locator("#amtShares1").fill("1000");
    assert.equal(await page.locator("#applyFederal").inputValue(),"");
    assert.equal(await page.locator("#applyCalifornia").count(),0);
    assert(!(await consent.isChecked()));
    await consent.check();
    // Schedule P also limits the care credit. An AMT edit requires both reviews.
    assert(!(await page.locator("#acceptCare").isChecked()));
    await page.locator("#acceptCare").check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.match(await page.locator("#balances").innerText(),/4,607.*balance .*93/);
    assert.match(await saveForm(page,"6251"),/3314/);
    assert.match(await saveForm(page,"CAP"),/1893/);
    await saveForm(page,"6251",true);
    await saveForm(page,"CAP",true);
    await savePrint(page,"US",10);
    await savePrint(page,"CA",20);
    const zip=await saveBundle(page,false);
    assert(zip.includes("Federal/6251-review.pdf") && zip.includes("California/CAP-review.pdf"));
    await page.getByRole("button",{name:"Add exercise"}).click();
    assert(await page.locator("#result").isHidden());
    await page.getByRole("button",{name:"Remove last exercise"}).click();
    await page.locator("#amtOptions").uncheck();
    assert.equal(await page.locator("#amtPrice1").count(),0);
    await consent.check();
    // Schedule P also limits the care credit. An AMT edit requires both reviews.
    assert(!(await page.locator("#acceptCare").isChecked()));
    await page.locator("#acceptCare").check();
    await review.click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.equal(await page.locator("#documents details").filter({hasText:"Form 6251"}).count(),0);
    assert.match(await page.locator("#balances").innerText(),/7,921.*1,800/);
}

async function verifyRefund(page,identity) {
    const box=page.locator("#deposits");
    await box.locator("summary").click();
    const federal=box.locator("#deposit-federal"), state=box.locator("#deposit-california");
    const consent=box.locator("input[type=checkbox]").nth(0), confirm=box.locator("input[type=checkbox]").nth(1);
    const save=box.getByRole("button",{name:"Save private print copies (.zip)"});
    const problem=box.getByRole("alert");
    await federal.selectOption("2");
    await state.selectOption("1");
    const account=async(index,number)=>{
        const group=box.locator("fieldset").nth(index);
        await group.locator("select").selectOption(index===0?"checking":"savings");
        const fields=group.locator("input[type=password]");
        for(const [i,s] of ["010000003","010000003",number,number].entries()) await fields.nth(i).fill(s);
    };
    await account(0,"00AAA-019");
    await account(1,"00941");
    await account(2,"00CA-004");
    const first=box.locator("fieldset").first();
    const amount=first.locator("input:not([type=password])");
    await amount.fill("7921");
    await consent.check();
    await confirm.check();
    await save.click();
    assert.match(await problem.innerText(),/positive whole-dollar/);
    await amount.fill("100");
    assert(!(await consent.isChecked()) && !(await confirm.isChecked()));
    assert.match(await box.innerText(),/Account 2 receives \$7,821/);
    const check=first.locator("input[type=password]").last();
    await check.fill("999");
    await confirm.check();
    await save.click();
    assert.match(await problem.innerText(),/two entries/);
    await check.fill("00AAA-019");
    await confirm.check();
    await save.click();
    assert.match(await problem.innerText(),/California attachment/);
    await consent.check();
    assert(!await box.evaluate(node=>node.outerHTML.includes("00AAA-019")));
    const saved=await download(page,save,"2025-private-print.zip");
    assert.equal(saved.readUInt16LE(saved.length-12),2);
    assert(saved.includes("Federal/Federal-private-review.pdf") && saved.includes("California/CA-private-review.pdf"));
    assert(saved.includes(Buffer.from("00CA-004").toString("hex")));
    assert.equal(await box.locator("input[type=password]").count(),0);
    assert.equal(await federal.inputValue(),"");
    assert.equal(await state.inputValue(),"");
    assert(!(await saveBundle(page,false)).includes(Buffer.from("00CA-004").toString("hex")));
    assert(!(await savePrint(page,"CA",12)).includes(Buffer.from("00CA-004").toString("hex")));
    // A second export must require fresh bank details, copy authorization
    // and independent permission for the editable files.
    const editable=box.locator("input[type=checkbox]").nth(2);
    const filled=box.getByRole("button",{name:"Save both filled returns with direct deposit (.zip)"});
    await federal.selectOption("2");
    await state.selectOption("1");
    await account(0,"00AAA-019");
    await account(1,"00941");
    await account(2,"00CA-004");
    await amount.fill("100");
    await confirm.check();
    await filled.click();
    assert.match(await problem.innerText(),/editable agency/);
    await editable.check();
    await filled.click();
    assert.match(await problem.innerText(),/California attachment/);
    await consent.check();
    assert(!(await editable.isChecked()));
    await editable.check();
    await amount.fill("125");
    for(const item of [editable,confirm,consent]) assert(!(await item.isChecked()));
    await consent.check();
    await confirm.check();
    await editable.check();
    const packet=await download(page,filled,"2025-private-filled.zip");
    assert(packet.includes("Federal/001-1040.pdf") && packet.includes("California/001-CA540.pdf") &&
        packet.includes("Federal-Copy/001-1040.pdf") && packet.includes("-8888.pdf"));
    for(const token of ["00AAA-019","00941","00CA-004"])
        assert(packet.includes(Buffer.from(token).toString("hex")));
    assert(!packet.includes(".xfdf") && !packet.includes("Start.html"));
    assert.equal(await box.locator("input[type=password]").count(),0);
    for(const item of [editable,confirm,consent]) assert(!(await item.isChecked()));
    const clean=page.locator("#preparedReturns");
    for(const control of await clean.locator("input[type=checkbox]").all()) await control.check();
    const ordinary=await download(page,clean.locator("button"),"2025-personal-filled.zip");
    assert(!ordinary.includes("-8888.pdf"));
    for(const token of ["00AAA-019","00941","00CA-004"])
        assert(!ordinary.includes(Buffer.from(token).toString("hex")));
    await federal.selectOption("1");
    await account(0,"Z000-129");
    await box.getByRole("button",{name:"Clear deposit details"}).click();
    assert.equal(await box.locator("input[type=password]").count(),0);
    await federal.selectOption("1");
    await account(0,"Z000-129");
    const stale=await box.locator("input[type=password]").last().elementHandle();
    await identity.fill("");
    assert.equal(await stale.evaluate(e=>e.value),"");
    assert.equal(await box.locator("details").count(),0);
}

async function verifyGrossComparison(page) {
    const field=id=>page.locator("#"+id);
    for(const box of await page.locator("#checks input").all()) await box.check();
    await page.locator("#activity select").selectOption("yes");
    await field("activityMode").selectOption("direct");
    assert(await field("grossComparison").isVisible());
    for(const [i,detail] of ["Box 14C $21,000.00 differs from code AJ gross $18,000.00",
                           "Box 14C $9,000.00 differs from code AJ gross $12,000.00"].entries()) {
        const row=page.locator("#businessActivity .allocation").nth(i);
        assert.equal(await row.locator("input").getAttribute("aria-describedby"),"activitySummary"+i);
        assert.equal(await row.locator("strong").innerText(),detail);
    }
    const desktop=page.viewportSize();
    await page.setViewportSize({width:390,height:844});
    assert(await field("businessActivity").evaluate(el=>el.scrollWidth<=el.clientWidth));
    await page.setViewportSize(desktop);
    await field("activityVerified").check();
    await field("review").click();
    assert.match(await field("error").innerText(),/box 14C/);
    assert(await field("result").isHidden());
    await field("grossVerified").check();
    await field("review").click();
    assert.equal(await field("error").innerText(),"");
    const k1=await saveForm(page,"K1-01");
    assert(k1.includes(">21000<") && k1.includes(">AJ*<"));
    await field("activityMode").selectOption("entered");
    assert(await field("result").isHidden());
    assert(!(await field("grossVerified").isChecked()));
    await field("activityGross0").fill("18000");
    await field("activityGross1").fill("12000");
    await field("grossVerified").check();
    await field("activityGross0").fill("17999");
    assert(!(await field("grossVerified").isChecked()));
    assert(await field("activityVerified").isDisabled());
    await field("clear").click();
    assert(await field("grossComparison").isHidden());
    assert.equal(await page.locator("#downloads button").count(),0);
}

async function verifyRentalQbi(page,sample) {
    const allocated=sample==="rental-allocate25", loss=sample==="rental-qbi-loss25";
    const text=await page.locator("#activity").innerText();
    assert(text.includes(allocated?"Rental A · birch · Excluded from QBI":
        loss?"Rental A · birch · Row 1 · Section 162":"Rental A · birch · Row 3 · Section 162"));
    if(!loss) assert(text.includes("Rental B · loft · Row "+(allocated?3:4)+" · Section 162"));
    const identity=page.locator("#identity");
    assert.equal(await identity.getByText(/Form 8995 · row/).count(),loss || allocated?1:2);
    assert.equal(await identity.getByText(/Form 8995 · row .*Rental birch/).count(),allocated?0:1);
    await page.locator("#activity select").first().selectOption("none");
    const checks=page.locator("#checks");
    for(const item of await checks.locator("input").all()) await item.check();
    const decision=checks.locator("label").filter({hasText:"section 162 business"}).locator("input");
    await decision.uncheck();
    await page.locator("#review").click();
    assert(await page.locator("#result").isHidden());
    await decision.check();
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    const form=await saveForm(page,"8995");
    assert(form.includes(">"+(loss?"-15000":allocated?"6890":sample==="ordinary25"?"9461":"9390")+"<"));
    const bundle=await saveBundle(page,false);
    assert(bundle.includes("Federal/8995-review.pdf"));
    assert.equal(bundle.includes("Federal/8582-review.pdf"),loss);
    await savePrint(page,"US");
    await savePrint(page,"CA");
    assert.equal(await page.locator("#preparedReturns").count(),0);
    if(sample==="rental-qbi25" || sample==="ordinary25") {
        await verifyMatchedBusinesses(page,sample);
    }
    await decision.uncheck();
    assert.equal(await page.locator("#preparedReturns").count(),0);
    assert(await page.locator("#result").isHidden());
    await page.locator("#clear").click();
    assert(!(await decision.isChecked()));
}

async function verifyMatchedBusinesses(page,sample) {
    const identity=page.locator("#identity");
    await page.locator("#personal").check();
    await page.locator("#residenceMode").selectOption("same");
    await page.locator("#filingCounty").fill("Sacramento");
    const fields=await identity.locator("input").all();
    const values=["Test","O'Neil","123456789","1985-03-16","A","Writing & Editing",
        "Other","Example","234567890","1986-08-23","","Clerk",
        "77 Example <A>","","Sacramento","95814","Test","Child","345678901","2012-01-07","Child",
        "Test","Child","456789012","2013-01-07","Child",
        "1 Test St, Fresno, CA 93701","1","2 Test St, Fresno, CA 93701","2",
        "","","","",
        ...(sample==="annual-household25"?[]:["Birch Rentals","primary","Loft Rentals","spouse"])];
    assert.equal(fields.length,values.length);
    for(const [i,input] of fields.entries()) await input.fill(values[i]);
    const rows=page.locator("#matchMembers fieldset");
    assert.equal(await rows.count(),2);
    const packet=(alias,num="01")=>require("node:path").join(require("node:path").dirname(process.argv[2]),
        "review.zip.linked-"+alias+".filled-K1-"+num);
    async function upload(i,alias,pattern,num) {
        const row=rows.nth(i);
        await row.locator("input[type=file]").setInputFiles(packet(alias,num));
        await row.getByRole("status").filter({hasText:pattern}).waitFor();
        assert.equal(await row.locator("input[type=file]").inputValue(),"");
    }
    if(sample==="rental-qbi25") {
        const row=rows.first();
        const incomplete=packet("north").replace(/\.filled-K1-01$/,".missing-activity");
        await row.locator("input[type=file]").setInputFiles(incomplete);
        await row.getByRole("status").filter({hasText:/ActivityAJ statement/}).waitFor();
        assert.equal(await fields[30].inputValue(),"");
        assert.equal(await fields[31].inputValue(),"");
        await page.locator("#review").click();
        assert.match(await page.locator("#error").innerText(),/north/);
    }
    if(sample==="annual-household25") {
        const row=rows.first();
        const missing=packet("north").replace(/\.filled-K1-01$/,".no-statement-a");
        await row.locator("input[type=file]").setInputFiles(missing);
        await row.getByRole("status").filter({hasText:/entries differ/}).waitFor();
        assert.equal(await fields[30].inputValue(),"");
    }
    await upload(0,"south",/recipient/);
    await page.locator("#review").click();
    assert.match(await page.locator("#error").innerText(),/north/);
    for(const [i,alias] of ["north","south"].entries()) {
        await upload(i,alias,/EIN ending/);
        const status=await rows.nth(i).getByRole("status").innerText();
        assert.match(status,/California gross receipts \$18,000/);
        assert.match(status,/Code AJ gross income \$18,000/);
        assert.match(status,/Code X ending obligations \$480/);
        assert.equal(await fields[30+i*2].inputValue(),"Example LLC "+(i+1));
        assert.equal(await fields[31+i*2].inputValue(),"12345678"+i);
        await page.locator("#review").click();
        assert.match(await page.locator("#error").innerText(),new RegExp(alias));
        const row=rows.nth(i),accept=row.getByRole("checkbox"),timing=row.locator("select");
        assert(await accept.isDisabled());
        assert.match(await row.innerText(),/debt reduction D \$120.00 · total \$3,720.00/);
        await timing.selectOption("stop");
        assert(await accept.isDisabled());
        await timing.selectOption("closing");
        const us=row.getByLabel("Federal opening basis"),ca=row.getByLabel("California opening basis");
        assert.equal(await us.inputValue(),"");
        await us.fill(i?"6700":"6600");
        await ca.fill("-1");
        assert(await accept.isDisabled());
        await ca.fill(i?"6400":"6500");
        assert.match(await row.innerText(),i?/Federal closing basis \$16,180/:/Federal closing basis \$16,080/);
        assert.match(await row.innerText(),i?/California closing basis \$15,880/:/California closing basis \$15,980/);
        await accept.check();
    }
    const field=id=>page.locator("#"+id);
    await field("amtTrade").selectOption("activities");
    const viewport=page.viewportSize();
    await page.setViewportSize({width:390,height:925});
    for(const key of ["amtRental0","amtRental1"]) {
        const rect=await field(key).boundingBox();
        assert(rect && rect.width>=220 && rect.x>=0 && rect.x+rect.width<=390);
    }
    await page.setViewportSize(viewport);
    assert(await field("amtVerified").isDisabled());
    await field("amtRental0").selectOption("yes");
    assert(await field("amtVerified").isDisabled());
    await field("amtRental1").selectOption("no");
    const mixed=sample==="ordinary25"?"$35,764.00":"$40,411.00";
    const both=sample==="ordinary25"?"$48,264.00":"$52,911.00";
    assert((await field("minimumTax").innerText()).includes("Household receipts $60,000.00 · Taxable business income "+mixed));
    await field("amtVerified").check();
    await field("acceptMinimum").check();
    await field("amtRental1").selectOption("yes");
    assert(!await field("acceptMinimum").isChecked());
    assert(!await field("amtVerified").isChecked());
    assert((await field("minimumTax").innerText()).includes("Household receipts $84,000.00 · Taxable business income "+both));
    await field("amtVerified").check();
    assert((await field("minimumTax").innerText()).includes("California business exclusion "+both));
    await rows.nth(1).getByRole("checkbox").uncheck();
    assert(await field("amtVerified").isDisabled());
    assert(!await field("amtVerified").isChecked());
    await rows.nth(1).getByRole("checkbox").check();
    await field("amtVerified").check();
    for(const id of ["acceptMinimum","acceptCare"]) await field(id).check();
    const filing=page.locator("#memberFiling select");
    assert.equal(await filing.count(),2);
    for(const i of [0,1]) assert.equal(await filing.nth(i).inputValue(),"");
    await filing.first().selectOption("filed");
    if(sample==="annual-household25") {
        for(const [status,expected] of [["",/south.*Confirm/],["federal",/south.*8082/],["different",/south.*missing/i]]) {
            await filing.last().selectOption(status);
            await page.locator("#review").click();
            assert.match(await field("error").innerText(),expected);
            assert(await field("result").isHidden());
        }
        await filing.last().selectOption("pending568");
        await page.locator("#review").click();
        assert.equal(await field("error").innerText(),"");
        assert.equal(await page.locator("#printSets li").filter({hasText:"CA540-568-02"}).count(),1);
        const unfiled=require("node:path").join(require("node:path").dirname(process.argv[2]),"review.zip.unfiled");
        await verifyPrepared(page,false,require("node:fs").readFileSync(unfiled));
    }
    await filing.last().selectOption("filed");
    assert(await field("result").isHidden());
    assert.equal(await page.locator("#preparedReturns").count(),0);
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    assert.equal(await page.locator("#printSets li").filter({hasText:"CA540-568"}).count(),0);
    const reference=require("node:path").join(require("node:path").dirname(process.argv[2]),"review.zip.filled-personal");
    await verifyPrepared(page,false,require("node:fs").readFileSync(reference));
    // Use each recipient's line 20c amount once, including after switching
    // from a combined amount to the private itemized receipts review.
    await field("amtTrade").selectOption("owned");
    assert(!await field("amtVerified").isChecked());
    assert.equal(await field("amtRental0").inputValue(),"");
    await field("amtItemize").check();
    for(const i of [0,1]) {
        assert.equal(await field("amtSource"+i).inputValue(),"18000.00");
        assert(!await field("amtSource"+i).isEditable());
    }
    for(const i of [2,3,4]) await field("amtSource"+i).fill(i===4?"0":"24000");
    assert.equal(await field("amtReceipts").inputValue(),"84000.00");
    await rows.nth(1).getByLabel("Federal opening basis").fill("6750");
    assert(!await rows.nth(1).getByRole("checkbox").isChecked());
    assert(await rows.nth(0).getByRole("checkbox").isChecked());
    assert.match(await rows.nth(1).innerText(),/Federal closing basis \$16,230/);
    assert.equal(await field("amtSource1").inputValue(),"");
    assert.equal(await field("amtReceipts").inputValue(),"");
    await field("amtSource1").fill("17999");
    await rows.nth(1).getByRole("checkbox").check();
    assert.equal(await field("amtSource1").inputValue(),"17999");
    assert.match(await field("minimumTax").innerText(),/differs from the matched member statement/);
    await field("amtSource1").fill("");
    assert.equal(await field("amtReceipts").inputValue(),"84000.00");
    await upload(1,"south",/recipient/,"02");
    assert.equal(await rows.nth(1).getByLabel("Federal opening basis").count(),0);
    assert.equal(await field("amtSource1").inputValue(),"");
    assert.equal(await field("amtReceipts").inputValue(),"");
    assert.equal(await field("amtSource0").inputValue(),"18000.00");
    await field("amtTrade").selectOption("none");
    for(const id of ["acceptMinimum","acceptCare"]) {
        assert(!await field(id).isChecked());
        await field(id).check();
    }
    assert(await page.locator("#result").isHidden());
    assert.equal(await fields[32].inputValue(),"");
    assert.equal(await fields[33].inputValue(),"");
    await rows.nth(1).getByRole("button",{name:"Clear match and enter manually"}).click();
    await fields[32].fill("Example LLC 2");
    await fields[33].fill("123456780");
    assert.equal(await filing.last().inputValue(),"");
    assert.equal(await filing.first().inputValue(),"filed");
    await filing.last().selectOption("filed");
    await page.locator("#review").click();
    assert.match(await page.locator("#error").innerText(),/distinct partnership/);
    assert(await page.locator("#result").isHidden());
    await fields[33].fill("123456781");
    assert.equal(await filing.last().inputValue(),"");
    await filing.last().selectOption("filed");
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    await fields[2].fill("123456788");
    assert.equal(await filing.first().inputValue(),"");
    assert(await page.locator("#result").isHidden());
    assert.equal(await fields[30].inputValue(),"");
    assert.equal(await fields[31].inputValue(),"");
    assert(!await rows.first().locator("input[type=checkbox]").isChecked());
}

async function verifyServices(page,business,annual=false,loss=false,allocated=false) {
    const activity=page.locator("#activity");
    const detail=await activity.innerText();
    if(loss) {
        assert(/box 14 · A net earnings or loss .*8,000.00/.test(detail));
        assert(detail.includes("Line 18c nondeductible expense $480.00"));
        assert(detail.includes("Line 18c nondeductible expense $320.00"));
    } else if(business) {
        assert(detail.includes("Form 1065 line 10 $3,000.00"));
        assert(detail.includes("California M-2 uses book income of $20,000.00"));
    } else {
        assert(detail.includes("$3,000.00") && detail.includes("$2,000.00"));
    }
    if(allocated) {
        assert(detail.includes("Gross $18,000.00 · Qualified income $11,054.00"));
        assert(detail.includes("Gross $21,000.00 · Qualified income $10,897.00"));
        assert.equal(await page.locator("#identity").getByText(/Form 8995 · row/).count(),0);
    }
    if(annual && !loss) {
        assert(detail.includes(business?"California income $12,480.00":"California AGI $172,911.00"));
        assert(detail.includes(business?"Line 18c nondeductible expense $480.00":"Form 540 line 16 · $960.00"));
    }
    await activity.locator("select").selectOption(business?"yes":"none");
    for(const box of await page.locator("#checks input").all()) await box.check();
    const confirmation=page.locator("#checks label").filter({
        hasText:annual?(business?"annual LLC tax in federal":"each annual LLC tax addition"):
            (business?"each service payment":"each final K-1 and recipient")
    }).locator("input");
    await confirmation.uncheck();
    await page.locator("#review").click();
    assert.equal(await page.locator("#documents details").count(),0);
    await confirmation.check();
    const cash=page.locator("#cashMethod select");
    assert.equal(await cash.count(),loss?3:0);
    if(loss) {
        const rejected=async pattern=>{
            await page.locator("#review").click();
            assert.match(await page.locator("#error").innerText(),pattern);
            assert(await page.locator("#result").isHidden());
            assert.equal(await page.locator("#downloads button").count(),0);
        };
        await rejected(/section 448/);
        await cash.nth(0).selectOption("current");
        await cash.nth(1).selectOption("other");
        await rejected(/member 2/);
        await cash.nth(2).selectOption("limited");
        await rejected(/40% of losses exceeds 35%/);
        await cash.nth(2).selectOption("exception");
        assert.match(await page.locator("#cashMethod [role=status]").innerText(),/0% counted/);
    }
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    if(business) {
        const center=page.locator("#centerQuestion select");
        assert.equal(await page.locator("#paperReview select").count(),0);
        assert.match(await page.locator("#paperReview").innerText(),/step 3/);
        assert.equal(await center.inputValue(),"");
        assert.match(await page.locator("#missing").innerText(),/Complete item C manually/);
        assert(!(await saveForm(page,"K1-01")).includes('name="f1_8[0]"'));
        for(const [method,value] of [["electronic","e-file"],["paper","Ogden, UT"],["",""]]) {
            await center.selectOption(method);
            if(method==="paper") {
                await federalPaperCounts(page,8);
                await page.locator("#paperVerified").check();
            }
            assert(await page.locator("#result").isHidden());
            await page.locator("#review").click();
            assert.equal(await page.locator("#error").innerText(),"");
            for(const id of ["K1-01","K1-02"]) {
                const xfdf=await saveForm(page,id);
                assert.equal(xfdf.includes('name="f1_8[0]"'),!!value);
                if(value) {
                    assert(xfdf.includes(">"+value+"<"));
                    const pdf=await saveForm(page,id,true);
                    assert(pdf.includes("/V <"+Buffer.from(value).toString("hex")+">"));
                }
            }
        }
    }
    const zip=await saveBundle(page,business,annual?2:0);
    if(annual) assert(zip.includes(business?"California/CAReceipts-01-review.pdf":"California/CAAdj-review.pdf"));
    if(!business) assert.equal(zip.includes("Federal/SE-spouse-review.pdf"),!allocated);
    for(const key of business?["1065","K1-01","K1-02"]:["E","SE-primary","8995"])
        assert(zip.includes("Federal/"+key+"-review.pdf"));
    if(allocated) await verifyOriginals(page,false,false);
    await savePrint(page,"US",undefined,business);
    await savePrint(page,"CA",undefined,business);
    if(annual && business && !loss) {
        // Older combined payments need explicit allocation before offering a penalty-only payment.
        const date=page.locator("#llcFilingDate"), charges=page.locator("#llcCharges");
        const card=page.locator('#payments [data-form="CA568"]');
        const reviewed=page.locator("#llcChargesVerified"), paid=page.locator("#llcAnnualVerified");
        await date.fill("2026-12-15");
        await charges.fill("33");
        await reviewed.check();
        await page.locator("#review").click();
        await card.locator("summary").click();
        assert.match(await card.innerText(),/allocation/);
        assert.equal(await card.locator("select").count(),0);
        await paid.check();
        assert(await page.locator("#result").isHidden());
        await page.locator("#review").click();
        await card.locator("summary").click();
        assert.match(await card.innerText(),/Line 21 · \$33\.00 due/);
        assert.equal(await card.locator("select").count(),1);
        await charges.fill("0");
        assert(!(await paid.isChecked()) && !(await reviewed.isChecked()));
        await reviewed.check();
        await page.locator("#review").click();
        assert.equal(await page.locator("#error").innerText(),"");
        assert.equal(await card.count(),0);
        assert.doesNotMatch(await page.locator("#paperReview").innerText(),/line 20 penalties/);
    }
    if(loss) {
        await cash.nth(1).selectOption("limited");
        assert(await page.locator("#result").isHidden());
        await page.locator("#clear").click();
        for(const c of await cash.all()) assert.equal(await c.inputValue(),"");
    }
    if(!business && annual && !allocated) {
        assert(detail.includes("Row 1 · north · primary · Qualified income $10,940.00"));
        assert(detail.includes("Row 2 · south · spouse · Qualified income $11,011.00"));
        assert.equal(await page.locator("#identity").getByText(/Form 8995 · row/).count(),0);
        await verifyMatchedBusinesses(page,"annual-household25");
    }
    await confirmation.uncheck();
    assert(await page.locator("#result").isHidden());
}

async function verifyOperatingCosts(page) {
    const activity=page.locator("#activity"), result=page.locator("#result");
    const text=await activity.innerText();
    assert(text.includes("Form 1065 · Line 21") && text.includes("Form 568 · Schedule B line 21"));
    assert(text.includes("Total $4,500.00") && text.includes("Total $10,000.00"));
    for(const box of await page.locator("#checks input").all()) await box.check();
    await activity.locator("select").selectOption("yes");
    await page.locator("#review").click();
    assert.equal(await page.locator("#error").innerText(),"");
    const zip=await download(page,page.locator("#downloads button"),"2025-LLC-review.zip");
    assert(zip.includes("Federal/1065-21-review.pdf") && zip.includes("California/CA568-B21-review.pdf"));
    const us=await savePrint(page,"US",9,true);
    const ca=await savePrint(page,"CA",16,true);
    assert(us.includes(Buffer.from("4,500").toString("hex")));
    assert(ca.includes(Buffer.from("10,000").toString("hex")));
    await page.locator("#clear").click();
    assert(await result.isHidden());
    assert.equal(await page.locator("#downloads button").count(),0);
}

async function main() {
    const [, , file, sample] = process.argv;
    assert(["ordinary25","rental-qbi25","rental-allocate25","rental-qbi-loss25","allocate25","allocate-south25","direct-loss25","direct-split25","direct-cancel25","expense-llc25","expense-family25","expense-full25","expense-excess25","expense-zero25","expense-turn25","expense-profit25","four-loss25","five-loss25","ca-five-loss25","covered-loss25","split-mixed25","split-state25","split-us25","split-higher25","split-closing25","state-prior25","federal-prior25","only-ca25","only-us25","combined25","mixed25","offset25","annual-north25","annual-household25","service-north25","service-household25","surtaxes25","withheld25","operating25","payroll-credit25","payroll-extension25","payroll-household25","family25","ocr-family25","installments25","wages25","annual-due25","fee-due25","single25","care25","workpay25","bank25","ca-only25","both-itemized25","ocr-itemized25","estimates25", "books25", "election25", "improvements25", "prior25", "basis25"].includes(sample));
    const browser = await chromium.launch({executablePath:process.env.CSWEET_TEST_CHROMIUM || undefined});
    try {
        const page = await browser.newPage({offline:true, serviceWorkers:"block"});
        page.setDefaultTimeout(7000);
        const errors = [];
        page.on("pageerror", e => errors.push(e.message));
        page.on("request", request => {
            if (!/^(file|blob):/.test(request.url())) errors.push("Unexpected network request");
        });
        // Timely controls, independent of the machine clock. Exercise later dates below.
        if(["books25","election25","annual-due25","fee-due25","annual-north25","service-north25","expense-llc25"].includes(sample))
            await page.clock.setFixedTime(new Date("2026-03-15T12:00:00Z"));
        await page.goto(pathToFileURL(file).href);
        if(sample==="allocate-south25") await verifyGrossComparison(page);
        else if(sample==="expense-llc25") await verifyServices(page,true,true,true);
        else if(sample==="annual-north25") await verifyServices(page,true,true);
        else if(sample==="service-north25") await verifyServices(page,true);
        else if(sample==="operating25") await verifyOperatingCosts(page);
        else await verify(page, sample);
        assert.deepEqual(errors, []);
        console.log(sample, "offline review, download and cleanup passed");
    } finally {
        await browser.close();
    }
}
main().catch(e => { console.error(e); process.exitCode = 1; });
