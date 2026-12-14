// Runs only on the synthetic Start.html checked by verify-official-kit.py.
// Playwright and Chromium are optional developer dependencies.
"use strict";
const assert = require("node:assert/strict");
const {readFile} = require("node:fs/promises");
const {pathToFileURL} = require("node:url");
const {chromium} = require(process.env.CSWEET_TEST_PLAYWRIGHT || "playwright");

async function saveData(page, id) {
    const row = page.locator("#documents details").filter({hasText:"Save " + id + " data"});
    await row.locator("summary").click();
    const [download] = await Promise.all([page.waitForEvent("download"), row.locator("button").click()]);
    assert.equal(download.suggestedFilename(), id + ".xfdf");
    try {
        return await readFile(await download.path(), "utf8");
    } finally {
        await download.delete();
    }
}

async function verify(page, sample) {
    const output = page.locator("#result");
    const review = page.locator("#review");
    const error = page.locator("#error");
    const choice = page.locator("#activity select");
    const description = page.locator("#activity input");
    const business = sample === "books25";
    const checks = await page.locator("#checks input").all();
    assert(checks.length > 4);
    await review.click();
    assert(await output.isHidden());
    for (const box of checks) await box.check();
    await review.click();
    assert.match(await error.innerText(), business ? /Answer Form 1065 Schedule B/ : /Answer Schedule E/);
    await choice.selectOption("no");
    if (sample === "improvements25") {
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
    if (business) {
        assert.match(await page.locator("#activity").innerText(), /Closing cash \$26,800/);
        assert.match(await output.textContent(), /16b · Yes/);
        const redacted = await saveData(page, "1065");
        assert.match(redacted, /26800/);
        assert.doesNotMatch(redacted, /Test LLC|123456780|12-3456780/);
        await page.locator("#personal").check();
        assert(await output.isHidden());
        const inputs = await page.locator("#identity input, #identity select").all();
        const values = [
            "Test LLC","123 Demo","Fresno","93701","123456780","202500001234","Retail","Household goods",
            "455219","455219","2021-04-07","2022-06-08","cash",
            "Partner One","1 Demo","Fresno","93701","123456789","manager","USA",
            "Partner Two","2 Demo","Fresno","93701","234567890","otherMember"
        ];
        assert.equal(inputs.length, values.length);
        for (const [i, input] of inputs.entries()) {
            if (await input.evaluate(e => e.tagName === "SELECT")) await input.selectOption(values[i]);
            else await input.fill(values[i]);
        }
        await review.click();
        assert.equal(await error.innerText(), "");
        const identified = await saveData(page, "1065");
        assert.match(identified, /Test LLC/);
        assert.match(identified, /12-3456780/);
        assert.doesNotMatch(identified, /123-?45-?6789|234-?56-?7890/);
    } else if (sample === "basis25") {
        const text = await page.locator("#activity").innerText();
        assert.match(text, /Loss entering passive review \$7,000\.00 .*suspended by basis for 2026 \$5,000\.00/);
        assert.match(text, /south · spouse · prior \$1,000\.00 .*current loss \$7,000\.00 .*allowed \$4,800\.00 .*suspended for 2026 \$3,200\.00/);
        for (const form of ["8582", "CA3801"]) {
            const data = await saveData(page, form);
            assert.match(data, /3200/);
            assert.match(data, /Sch E 28B/);
        }
    } else if (sample === "prior25") {
        const reviewText = await page.locator("#activity").innerText();
        assert.match(reviewText, /loft · prior \$13,000\.00 .*allowed \$4,750\.00 .*suspended for 2026 \$8,250\.00/);
        assert.match(reviewText, /north · primary · prior \$18,000\.00 .*allowed \$12,000\.00 .*suspended for 2026 \$6,000\.00/);
        for (const form of ["8582", "CA3801"]) {
            const data = await saveData(page, form);
            assert.match(data, /39000/);
            assert.match(data, /Sch E 28A/);
        }
    } else {
        const rental = await saveData(page, "E");
        assert.match(rental, /Association dues/);
        assert.match(rental, /24950/);
    }
    await page.locator("#clear").click();
    assert(await output.isHidden());
    assert.equal(await page.locator("#documents").textContent(), "");
    assert.equal(await choice.inputValue(), "");
    if (sample === "improvements25") assert.equal(await description.inputValue(), "");
    assert(await page.locator("#identity input").evaluateAll(items => items.every(x => !x.value)));
    assert.equal(await page.locator("input:checked").count(), 0);
}

async function main() {
    const [, , file, sample] = process.argv;
    assert(["books25", "improvements25", "prior25", "basis25"].includes(sample));
    const browser = await chromium.launch({executablePath:process.env.CSWEET_TEST_CHROMIUM || undefined});
    try {
        const page = await browser.newPage({offline:true, serviceWorkers:"block"});
        page.setDefaultTimeout(7000);
        const errors = [];
        page.on("pageerror", e => errors.push(e.message));
        page.on("request", request => {
            if (!/^(file|blob):/.test(request.url())) errors.push("Unexpected network request");
        });
        await page.goto(pathToFileURL(file).href);
        await verify(page, sample);
        assert.deepEqual(errors, []);
        console.log(sample, "offline review, download and cleanup passed");
    } finally {
        await browser.close();
    }
}
main().catch(e => { console.error(e); process.exitCode = 1; });
