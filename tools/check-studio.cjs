// Run the built Studio in a disposable project. All AI traffic stays on loopback.
const assert = require("node:assert/strict");
const { execFileSync, spawn } = require("node:child_process");
const { once } = require("node:events");
const fs = require("node:fs");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const { chromium, firefox, webkit } = require("playwright-core");

const root = path.resolve(__dirname, "..");
const cli = process.env.LOCC_CLI || "dotnet";
const prefix = process.env.LOCC_CLI ? [] : [path.join(root, "src/Locc.Cli/bin/Release/net10.0/locc.dll")];
const work = fs.mkdtempSync(path.join(os.tmpdir(), "locc-studio-"));
const project = path.join(work, "LocalizationData");
const contextProject = path.join(work, "Context");
const emptyProject = path.join(work, "New game");
const exchangeProject = path.join(work, "JSON exchange");
const singleProject = path.join(work, "Single-stage project");
const localProject = path.join(work, "Local workflow");
const suggestionProject = path.join(work, "AI suggestions");
const headlessProject = path.join(work, "Headless jobs");
const headlessTools = path.join(work, "Local tools");
const providersFile = path.join(headlessTools, "providers.json");
const studioProviders = path.join(work, "studio-providers.json");
const incompleteProviders = path.join(work, "incomplete-providers.json");
const replies = [];
const menu = path.join(project, "translations/en/menu.json");
const read = file => JSON.parse(fs.readFileSync(file, "utf8"));
const write = (file, value) => fs.writeFileSync(file, JSON.stringify(value, null, 2));
const current = () => Object.values(read(menu).entries)[0].current;
let hold = true;
let received = 0;
const apiDispatches = [];

const server = http.createServer(async (request, response) => {
    const chunks = [];
    for await (const chunk of request) chunks.push(chunk);
    const body = JSON.parse(Buffer.concat(chunks));
    if (request.url !== "/studio/chat/completions") {
        const id = {"/v1/chat/completions":"chatgpt","/api/v1/chat/completions":"openrouter",
            "/v1/messages":"anthropic","/v1beta/models/linter:generateContent":"google-ai","/custom/v1/chat/completions":"custom-api"}[request.url];
        assert.ok(id,request.url);
        const key = request.headers["x-api-key"] || request.headers["x-goog-api-key"] || request.headers.authorization?.slice(7);
        assert.equal(key,"fixture-only-"+id);
        const input = JSON.parse(id === "google-ai" ? body.contents[0].parts[0].text : body.messages.at(-1).content);
        assert.deepEqual(input.items.map(row => row.key),["menu.play"]);
        assert.equal(input.locale,"");
        apiDispatches.push(id);
        const content = JSON.stringify({items:[{n:1,issues:[]}]});
        const result = id === "google-ai" ? {candidates:[{finishReason:"STOP",content:{role:"model",parts:[{text:content}]}}]}
            : id === "anthropic" ? {type:"message",role:"assistant",stop_reason:"end_turn",content:[{type:"text",text:content}]}
            : {choices:[{finish_reason:"stop",message:{role:"assistant",content}}]};
        response.setHeader("Content-Type","application/json");
        response.end(JSON.stringify(result));
        return;
    }
    const input = JSON.parse(body.messages[1].content);
    assert.deepEqual(input.items.map(row => row.key), ["menu.play"]);
    let item;
    if (replies.length) {
        item = {n:1,...replies.shift()};
        assert.equal(body.model,item.verdict ? "checker" : item.issues ? "linter" : "writer");
        if (body.model === "linter") {
            assert.equal(input.locale,"");
            assert.equal(input.items[0].translation,undefined);
            assert.equal(input.items[0].sourceLocale,"ja");
        }
    } else {
        received++;
        if (hold) return;
        item = body.model === "writer" ? { n: 1, text: "Enter game" } : { n: 1, verdict: "pass", issues: [] };
    }
    response.setHeader("Content-Type", "application/json");
    response.end(JSON.stringify({
        choices: [{ finish_reason: "stop", message: { content: JSON.stringify({ items: [item] }) } }],
        usage: { prompt_tokens: 9, completion_tokens: 5 }
    }));
});

async function launch(folder, browser) {
    const env = { ...process.env };
    // Always isolate tests from personal CLI installations and account settings.
    env.LOCC_AI_CONFIG = folder === headlessProject ? providersFile : folder === emptyProject ? incompleteProviders
        : folder === localProject ? path.join(work, "not-installed.json") : studioProviders;
    env.CODEX_HOME = path.join(work, "test-codex-home");
    const processHandle = spawn(cli, [...prefix, "studio", "--project", folder], { env, stdio: ["ignore", "pipe", "inherit"] });
    const exit = once(processHandle, "exit");
    const first = await Promise.race([once(processHandle.stdout, "data"), exit]);
    const session = JSON.parse(String(first[0]));
    assert.ok(session.url, "Studio did not start");
    const context = await browser.newContext({viewport:{width:1440,height:900},locale:"zh-CN"});
    const page = await context.newPage();
    const errors = [];
    page.setDefaultTimeout(10000);
    page.on("pageerror", error => errors.push(error.message));
    await page.route("**/*", route => new URL(route.request().url()).origin === new URL(session.url).origin
        ? route.continue() : route.abort());
    try {
        await page.goto(session.url);
        assert.equal(await page.locator("#identity,#avatar,#reviewerName,#authorName,#byline").count(),0,
            "Local editing must not require reviewer settings or show attribution");
        if (folder === emptyProject || folder === exchangeProject) {
            if (folder === exchangeProject) await exchangeFiles(page);
            else {
                await definitions(page);
                await usableProvider(page);
            }
            assert.deepEqual(errors, []);
            return;
        }
        await page.waitForSelector("#rows .data-row");
        assert.equal(new URL(page.url()).hash, "");
        if (folder === contextProject) {
            await contextDetails(page);
        } else if (folder === headlessProject) {
            await headlessJobs(page);
            await providerJobs(page);
        } else if (folder === suggestionProject) {
            await suggestions(page);
        } else if (folder === singleProject) {
            await optionalReview(page);
        } else if (folder === localProject) {
            await previewProviders(page);
            await localWorkflow(page);
            await autosave(page);
            await protectedProposal(page);
            await preserveLineBreaks(page);
        } else if (folder === project) {
            await page.locator(".data-row").filter({hasText:"test.multi_select"}).click();
            await page.waitForFunction(() => document.getElementById("detailKey").textContent === "test.multi_select");
            await page.click("#editSource");
            await page.waitForSelector("#definitionDialog[open]");
            assert.equal(await page.locator("#definitionText").evaluate(field => field.scrollTop),0,"MF2 starts at the first line");
            await page.click("#closeDefinition");
            await page.locator(".data-row").filter({hasText:"menu.play"}).click();
            await initialLanguages(browser, session.url);
            await interfaceLanguages(page);
            await editorLinks(page, session.url);
            await searchAndExport(page);
            await focusedReview(page);
            await inlineNavigation(page);
            await delayedDialogs(page);
            await delayedReview(page);
            await workflow(page);
        } else {
            await largeList(page,session.url);
        }
        assert.deepEqual(errors, []);
    } catch (error) {
        console.error("Visible diagnostic:", await page.locator("#messageBar").textContent());
        console.error("Active dialog:", await page.locator("#dialogBody").textContent());
        console.error("Table window:", await page.locator("#range").textContent(),
            "Rows:", await page.locator("#rows .data-row").count(),
            "Selected key:", await page.locator("#detailKey").textContent());
        console.error(errors);
        throw error;
    } finally {
        await context.close();
        processHandle.kill();
        await exit;
    }
}

async function contextDetails(page) {
    const source = read(path.join(contextProject,"messages/shop.json")).messages;
    const file = path.join(contextProject,"translations/en/shop.json");
    const purchase = source.purchase_success;
    const saved = () => read(file).entries[purchase.id];
    const original = fs.readFileSync(file);
    const modal = page.locator("#modal");
    const body = page.locator("#dialogBody");
    const candidate = page.locator("#proposalHint");
    const row = key => page.locator("#rows .data-row").filter({hasText:key});
    await page.waitForSelector("#text-current");
    await row("shop.purchase_success").click();
    await candidate.waitFor();
    const parameter = page.getByRole("combobox",{name:"itemName",exact:true});
    await parameter.fill("Potion");
    for (const [locale,nearby,label] of [["zh-CN","相邻台词","候选译文"],["ja","前後のセリフ","翻訳候補"],["en","Nearby messages","Candidate"]]) {
        await page.selectOption("#uiLanguage",locale);
        await page.click("#context");
        const scope = await modal.innerText();
        assert.ok(!scope.includes(purchase.id),"Context should not display the internal UUID");
        assert.doesNotMatch(scope,/当前译文|候选译文|現在の訳文|翻訳候補|Current translation|Candidate|\$itemName|You obtained|You received/);
        assert.equal(await modal.locator("#accept,#reject,#proposalText").count(),0);
        assert.deepEqual(await body.locator("h3").allTextContents(),[nearby]);
        assert.ok(scope.includes("shop.purchase_success"));
        assert.ok(scope.includes("shop.buy_confirm"));
        assert.ok(scope.includes(source.buy_confirm.text),"Neighboring MF2 source remains intact");
        await page.click("#dismiss");
        assert.equal(await parameter.inputValue(),"Potion");
        assert.equal(await candidate.getAttribute("aria-label"),label);
        await candidate.click();
        assert.equal(await page.innerText("#dialogTitle"),label);
        assert.equal(await page.textContent("#proposalText"),saved().candidate.text);
        assert.ok(await page.isEnabled("#accept"));
        assert.ok(await page.isEnabled("#reject"));
        await page.click("#dismiss");
        for (const width of [900,390,320]) {
            await page.setViewportSize({width,height:740});
            assert.ok(await candidate.isVisible());
            assert.ok(await page.locator(".review-head").evaluate(el=>el.scrollWidth<=el.clientWidth+1),
                "The candidate and context controls must fit at " + width);
        }
        await page.setViewportSize({width:1440,height:900});
    }
    assert.deepEqual(fs.readFileSync(file),original);
    await page.selectOption("#uiLanguage","zh-CN");
    await row("shop.buy_confirm").click();
    await candidate.waitFor({state:"hidden"});
    await page.click("#context");
    const guidance = await body.innerText();
    for (const text of ["Confirm <b>purchase</b>","Checkout","購入 → Buy","shop.purchase_success"]) {
        assert.ok(guidance.includes(text),text);
    }
    assert.equal(await body.locator("b").count(),0);
    await page.click("#dismiss");
    await row("menu.play").click();
    await page.locator("#detailKey").filter({hasText:"menu.play"}).waitFor();
    await page.click("#context");
    assert.match(await body.innerText(),/暂无上下文/);
    await page.click("#dismiss");
    const data = read(file);
    const entry = data.entries[purchase.id];
    entry.current.issues = [{code:"tone",severity:"warning",message:"Check original tone"}];
    entry.candidate.issues = [{code:"term",severity:"warning",message:"Check proposed term"}];
    write(file,data);
    await page.reload();
    await row("shop.purchase_success").click();
    await candidate.waitFor();
    await page.click("#context");
    assert.match(await body.innerText(),/Check original tone/);
    assert.doesNotMatch(await body.innerText(),/Check proposed term|当前译文|候选译文|\$itemName/);
    await page.click("#dismiss");
    assert.match(await candidate.getAttribute("aria-label"),/有问题/);
    await candidate.click();
    assert.match(await body.innerText(),/Check proposed term/);
    assert.doesNotMatch(await body.innerText(),/Check original tone/);
    await body.getByRole("button",{name:"标记已解决"}).click();
    await page.waitForFunction(()=>!document.querySelector("#proposalHint").getAttribute("aria-label").includes("有问题"));
    assert.equal(saved().candidate.issues[0].resolved,true);
    assert.ok(!saved().current.issues[0].resolved);
    assert.ok((await page.innerText("#issueCount")).includes("有问题"));
    const writes = [];
    page.on("request",req=>{ if (req.url().endsWith("/api/write")) writes.push(req.postDataJSON()); });
    const next = await pauseResponse(page,"**/api/message/**");
    await page.click("#next");
    await next.pending;
    await candidate.click();
    await next.resume();
    await page.waitForFunction(()=>document.querySelector("#detailKey").textContent!=="shop.purchase_success");
    await page.click("#reject");
    await page.locator("#toast").filter({hasText:"当前消息已变化"}).waitFor();
    assert.deepEqual(writes,[],"An old dialog cannot change the previous or next row");
    console.log("Compact context, source guidance, separate candidate actions and preserved parameter values passed.");
}

async function workflowRaces(page,command) {
    const control = page.locator("#reviewEnabled");
    const row = key => page.locator(".data-row").filter({hasText:key});
    const selected = key => page.waitForFunction(name=>document.querySelector("#detailKey").textContent===name,key);
    await row("menu.play").locator(".cell").last().dblclick();
    const inline = page.locator("#rows .cell input");
    await inline.waitFor();
    let resume;
    const hold = new Promise(resolve=>resume=resolve);
    await page.route("**/api/message/**",async route=>{
        const response = await route.fetch();
        await hold;
        await route.fulfill({response});
    },{times:1});
    const read = page.waitForRequest("**/api/message/**");
    const changed = page.locator("#messageBar").filter({hasText:"项目设置已变化"});
    command("project", "review","on");
    await Promise.race([read,changed.waitFor()]);
    await inline.fill("Typing during switch");
    resume();
    await page.waitForSelector("#reviewEnabled:enabled");
    assert.equal(await page.inputValue("#text-current"),"Typing during switch","Never discard inline edits on a workflow change");
    assert.ok(await inline.evaluate(e=>document.activeElement===e));
    await inline.press("Escape");
    await changed.locator("button").click();
    await page.waitForSelector("#reviewEnabled:enabled:checked");

    // Select a different row between a CLI workflow change and the next file-watcher tick.
    const watch = await pauseResponse(page,"**/api/version");
    await watch.pending;
    command("project", "review","off");
    await row("shop.buy_confirm").click();
    await selected("shop.buy_confirm");
    await page.waitForSelector("#reviewEnabled:enabled");
    const presented = await control.isChecked();
    const filters = await page.locator("#filters button").evaluateAll(all=>all.map(b=>b.dataset.status));
    await watch.resume();
    assert.equal(presented,false,"A finalizing edit must never appear under a separate-review switch");
    assert.deepEqual(filters,["all","pending","translated"]);
    assert.ok(!await page.isVisible("#reviewOption"));
    await row("menu.play").click();
    await selected("menu.play");
}

async function optionalReview(page) {
    const file = path.join(singleProject,"translations/en/menu.json");
    const config = path.join(singleProject,"loc.json");
    const current = () => Object.values(read(file).entries)[0].current;
    const control = page.locator("#reviewEnabled");
    const field = page.locator("#text-current");
    const note = page.locator("#comment");
    const command = (...args) => execFileSync(cli,[...prefix,...args,"--project",singleProject]);
    const filters = () => page.locator("#filters button").evaluateAll(all=>all.map(b=>b.dataset.status));
    const waitStage = async stage => {
        await page.locator("#detailState ." + stage).waitFor();
        await page.waitForSelector("#reviewEnabled:enabled");
    };
    async function toggle(enabled,stage) {
        const response = page.waitForResponse("**/api/workflow");
        await control.click();
        assert.equal((await response).status(),200);
        await waitStage(stage);
        assert.equal(await control.isChecked(),enabled);
        assert.equal(read(config).workflow.reviewEnabled,enabled);
    }
    async function job(task,item) {
        replies.push(item);
        await page.click("#ai");
        await page.selectOption("#aiTask",task);
        await page.click("#startJob");
        await page.click("#confirmJob");
        await page.locator("#runState").getByText("处理完成",{exact:true}).waitFor();
        const updated = page.waitForResponse("**/api/message/**");
        await page.click("#dismiss");
        await updated;
        await page.waitForSelector("#reviewEnabled:enabled");
        assert.deepEqual(replies,[]);
    }
    await field.waitFor();
    assert.ok(await control.isVisible(),"The project review switch must appear in the sidebar");
    assert.equal(await control.isChecked(),false);
    assert.deepEqual(await filters(),["all","pending","translated"]);
    assert.ok(!await page.isVisible("#reviewOption"));
    for (const [lang,tasks] of [["ja",["翻訳","原文チェック"]],["en",["Translate","Check source"]],["zh-CN",["翻译","原文检查"]]]) {
        await page.selectOption("#uiLanguage",lang);
        await page.click("#ai");
        await page.waitForSelector("#aiTask");
        assert.deepEqual(await page.locator("#aiTask option").allTextContents(),tasks);
        await page.click("#dismiss");
        await page.click("#shortcuts");
        assert.doesNotMatch(await page.innerText("#dialogBody"),/校对稿|完成校对|校正案|校正を完了|review draft|translation or review/i);
        await page.click("#dismiss");
        for (const width of [1000,390,320]) {
            await page.setViewportSize({width,height:780});
            if (width<861) await page.click("#toggleMenu");
            assert.ok(await control.isVisible());
            assert.ok(await page.locator("#side").evaluate(node=>node.scrollWidth<=node.clientWidth+1));
            if (width<861) await page.click("#toggleMenu");
        }
        await page.setViewportSize({width:1440,height:900});
    }
    await workflowRaces(page,command);
    await job("lint-source",{issues:[{code:"purpose",severity:"info",message:"Add a screen name."}]});
    await page.locator("#sourceCheckCount").filter({hasText:"1"}).waitFor();
    await job("translate",{text:"Start"});
    await page.locator("#aiResults").filter({hasText:"AI 初译"}).waitFor();
    assert.equal(current().state,"draft");
    assert.equal(await field.inputValue(),"Start");
    await note.fill("Keep the note");
    await control.click();
    assert.ok(!await control.isChecked(),"Switching must not discard an unsaved note");
    assert.equal(await note.inputValue(),"Keep the note");
    await field.fill("Play now");
    await field.press("Control+s");
    await page.waitForFunction(()=>document.querySelector("#text-current").dataset.saved==="Play now");
    await waitStage("pending");
    assert.equal(current().state,"draft");
    await field.press("Control+Shift+Enter");
    await waitStage("translated");
    assert.equal(current().state,"approved");
    assert.equal(await page.innerText("#percent"),"20%");
    assert.equal(await field.getAttribute("readonly"),"");
    assert.equal(await page.locator("#text-review").count(),0);
    assert.doesNotMatch(await page.innerText("#toast"),/校对/);
    for (const id of ["reviewOption","approve","syncReview","complete","autosaveOption"]) assert.ok(!await page.isVisible("#"+id),id);
    assert.ok(await page.isVisible("#reopen"));
    const final = current();
    await note.fill("Signed off");
    await page.click("#save");
    await page.waitForFunction(()=>document.querySelector("#comment").dataset.saved==="Signed off");
    assert.deepEqual(current(),final);
    await page.click('#filters [data-status="translated"]');
    await waitStage("translated");
    await toggle(true,"approved");
    assert.deepEqual(current(),final);
    assert.equal(await page.innerText("#detailKey"),"menu.play");
    assert.equal(await page.getAttribute('#filters [data-status="approved"]',"aria-pressed"),"true");
    await page.reload();
    await waitStage("approved");
    assert.ok(await control.isChecked());
    await page.click("#ai");
    await page.waitForSelector("#aiTask");
    assert.deepEqual(await page.locator("#aiTask option").allTextContents(),["翻译","校对","原文检查"]);
    await page.click("#dismiss");
    await page.click("#reopen");
    await waitStage("pending");
    assert.ok(await page.isVisible("#alsoReview"));
    await page.click("#complete");
    await waitStage("translated");
    assert.equal(current().state,"draft");
    const proof = page.locator("#text-review");
    await proof.fill("Play again");
    await control.click();
    assert.ok(await control.isChecked());
    assert.equal(await proof.inputValue(),"Play again");
    await page.click("#syncReview");
    await page.waitForFunction(()=>document.querySelector("#text-current").value==="Play again");
    const submitted = fs.readFileSync(file);
    await toggle(false,"pending");
    assert.deepEqual(fs.readFileSync(file),submitted,"Disabling must never approve a submission");
    assert.equal(await field.inputValue(),"Play again");
    assert.equal(await note.inputValue(),"Signed off");
    assert.equal(await page.innerText("#percent"),"0%");
    await page.click("#complete");
    await waitStage("translated");
    await job("translate",{text:"Start over"});
    await page.waitForSelector("#applySuggestion");
    assert.equal(await field.inputValue(),"Play again");
    assert.ok(await page.isDisabled("#applySuggestion"));
    await page.click("#proposalHint");
    assert.ok(await page.isDisabled("#accept"));
    await page.click("#dismiss");
    await page.click("#reopen");
    await waitStage("pending");
    await page.click("#applySuggestion");
    assert.equal(await field.inputValue(),"Start over");
    await page.click("#complete");
    await waitStage("translated");
    assert.equal(current().state,"approved");
    assert.equal(current().text,"Start over");
    await page.click("#calibration");
    await page.locator("#checkDetails").filter({hasText:"Add a screen name."}).waitFor();
    await page.click("#dismiss");
    await page.click('#filters [data-status="translated"]');
    await waitStage("translated");
    command("project", "review","on");
    await waitStage("approved");
    command("project", "review","off");
    await waitStage("translated");
    assert.equal(await page.innerText("#detailKey"),"menu.play");
    assert.equal(await control.isChecked(),false);
    await page.click('#filters [data-status="all"]');
    await page.locator(".data-row").filter({hasText:"shop.buy_confirm"}).click();
    const count = page.getByRole("combobox",{name:"count"});
    await count.fill("2");
    await toggle(true,"pending");
    assert.equal(await count.inputValue(),"2");
    await toggle(false,"pending");
    assert.equal(await count.inputValue(),"2");
    assert.equal(await page.innerText("#detailKey"),"shop.buy_confirm");
    await toggle(true,"pending");
    await page.click("#complete");
    await waitStage("translated");
    await page.click('#filters [data-status="translated"]');
    await proof.waitFor();
    const shopFile = path.join(singleProject,"translations/en/shop.json");
    const checked = fs.readFileSync(shopFile);
    await proof.fill("Local correction");
    command("project", "review","off");
    await page.locator("#messageBar").filter({hasText:"项目设置已变化"}).waitFor();
    assert.equal(await proof.inputValue(),"Local correction");
    const refused = page.waitForResponse("**/api/write");
    await page.click("#syncReview");
    assert.equal((await refused).status(),409,"An old review draft cannot be silently finalized");
    assert.deepEqual(fs.readFileSync(shopFile),checked);
    await page.locator("#dialogBody").getByText("Local correction",{exact:true}).waitFor();
    await page.getByRole("button",{name:"放弃本地修改并重载"}).click();
    await page.waitForSelector("#reviewEnabled:enabled:not(:checked)");
    assert.equal(await page.innerText("#detailKey"),"shop.buy_confirm","Reload must follow the same UUID to its new stage");
    await waitStage("pending");
    await page.click('#filters [data-status="all"]');
    for (const key of ["shop.buy_confirm","shop.purchase_success","test.literal","test.multi_select"]) {
        await page.locator(".data-row").filter({hasText:key}).click();
        await page.locator("#detailKey").getByText(key,{exact:true}).waitFor();
        await page.click("#complete");
        await waitStage("translated");
    }
    assert.equal(await page.innerText("#percent"),"100%");
    assert.equal(JSON.parse(command("build","--profile","release","--out",path.join(work,"single-out"))).success,true);
    console.log("Optional review, protected AI drafts, source checks, mode changes, progress and offline release passed.");
}

async function sourceChecks(page) {
    const badge = page.locator("#sourceCheckCount");
    const details = page.locator("#checkDetails");
    const confirm = page.locator("#confirmFinding");
    assert.ok(await page.isVisible(".topbar #calibration"),"Review statistics must be visible next to job history");
    await badge.filter({hasText:"1"}).waitFor();
    await page.click("#aiLogButton");
    const history = page.locator("#jobHistory");
    await history.waitFor();
    const earlier = history.locator("option").filter({hasText:"原文检查"});
    await history.selectOption(await earlier.getAttribute("value"));
    await page.click("#viewSourceCheck");
    await details.getByText("What starts?",{exact:true}).waitFor();
    const previous = await page.inputValue("#checkHistory");
    assert.equal(await page.innerText("#dialogTitle"),"审校统计");
    assert.match(await details.innerText(),/Specify <b>new game<\/b> in the description/);
    assert.equal(await details.locator("b").filter({hasText:"new game"}).count(),0);
    assert.ok((await details.innerText()).includes("開始"));
    assert.equal(await page.locator("#checkList button").count(),1);
    assert.match(await page.innerText("#checkSummary"),/2 条意见/);
    await page.selectOption("#checkSeverity","error");
    assert.ok(!await confirm.isVisible());
    await page.selectOption("#checkSeverity","info");
    assert.match(await details.innerText(),/What starts\?/,"Confirming a message must not hide its other findings");
    assert.match(await page.locator("#checkDetails .inspection-issue").first().innerText(),/Check the platform/);
    await page.selectOption("#checkSeverity","");
    await page.fill("#checkSearch","other.key");
    assert.equal(await page.locator("#checkList button").count(),0);
    assert.ok(!await confirm.isVisible());
    await page.fill("#checkSearch","What STARTS");
    await page.click("#inspectSource");
    await page.waitForSelector("#definitionDialog[open]");
    assert.equal(await page.inputValue("#definitionKey"),"menu.play");
    await page.click("#cancelDefinition");
    await confirm.click();
    await page.locator('#confirmFinding[aria-pressed="true"]').waitFor();
    assert.ok(!await badge.isVisible());
    await page.check("#pendingChecks");
    assert.equal(await page.locator("#checkList button").count(),0);
    assert.match(await details.innerText(),/已全部确认/);
    await page.uncheck("#pendingChecks");
    await page.click("#translationStats");
    await page.locator("#dialogBody td").getByText("custom-api/writer",{exact:true}).first().waitFor();
    assert.equal(await page.innerText('[data-total="unreviewed"] strong'),"2");
    await page.click("#dismiss");
    await page.reload();
    await page.waitForSelector("#applySuggestion");
    await page.click("#calibration");
    await page.locator('#confirmFinding[aria-pressed="true"]').waitFor();
    await confirm.click();
    await badge.waitFor();
    assert.equal(await badge.innerText(),"1");
    await page.click("#dismiss");
    for (const lang of ["ja","en","zh-CN"]) {
        await page.selectOption("#uiLanguage",lang);
        await page.click("#calibration");
        await confirm.waitFor();
        assert.equal(await confirm.innerText(),{ja:"確認済みにする",en:"Mark as seen","zh-CN":"标记已确认"}[lang]);
        for (const width of [980,680,390,320]) {
            await page.setViewportSize({width,height:760});
            assert.ok(await page.evaluate(() => [document.documentElement,document.querySelector(".topbar"),
                document.querySelector("#dialogBody"),document.querySelector("#checkDetails"),
                document.querySelector("#dialogActions button")].every(
                el=>el.scrollWidth <= el.clientWidth+1)),lang + " source checks at " + width);
            assert.ok(await confirm.evaluate(node=>node.getBoundingClientRect().bottom <=
                document.getElementById("dialogBody").getBoundingClientRect().bottom+1),
                "The confirmation action must remain visible at " + width);
        }
        await page.setViewportSize({width:1440,height:900});
        await page.click("#dismiss");
    }
    // Studio may also stay open while a separate CLI finishes a local check.
    replies.push({issues:[]});
    const env = {...process.env,LOCC_AI_CONFIG:studioProviders};
    const child = spawn(cli,[...prefix,"ai", "check-source","--provider","custom-api","--keys","menu.play","--cache","off","--project",suggestionProject],
        {env,stdio:["ignore","ignore","inherit"]});
    assert.equal((await once(child,"exit"))[0],0);
    assert.deepEqual(replies,[]);
    await page.click("#refresh");
    await badge.waitFor({state:"hidden",timeout:3500});
    await page.click("#calibration");
    await page.locator("#dialogBody .check-empty").getByText("本次检查未发现问题。").waitFor();
    assert.equal(await page.locator("#checkHistory option").count(),2);
    await page.selectOption("#checkHistory",previous);
    await details.getByText("What starts?",{exact:true}).waitFor();
    assert.ok(!await badge.isVisible(),"Inspecting an older report must not change the latest count");
    await page.click("#dismiss");
    console.log("Studio and CLI source checks, text-only suggestions, editing, filters and local confirmations passed.");
}

async function suggestions(page) {
    const file = path.join(suggestionProject,"translations/en/menu.json");
    const entry = () => Object.values(read(file).entries)[0];
    const panel = page.locator("#aiResults");
    const use = page.locator("#applySuggestion");
    const field = page.locator("#text-current");
    const review = page.locator("#text-review");
    const note = page.locator("#comment");
    const writes = [];
    async function checkSuggestionLayout() {
        assert.ok(await page.isVisible(".pane.preview #aiResults"),"AI suggestions belong in the runtime preview pane");
        const heights = () => page.locator("#viewport,.pane.source,#referenceFields,#workFields").evaluateAll(nodes =>
            nodes.map(node => node.clientHeight));
        const expanded = await heights();
        const toggle = page.locator("#suggestionToggle");
        await toggle.click();
        assert.ok(!await use.isVisible());
        assert.deepEqual(await heights(),expanded,"Collapsing AI feedback must not resize the list or the editor");
        await toggle.click();
        assert.deepEqual(await heights(),expanded);
        assert.ok(await page.evaluate(() => Math.abs(document.querySelector("#reviewPanels").getBoundingClientRect().bottom -
            document.querySelector(".review-foot").getBoundingClientRect().top) <= 1),"All columns reach the action bar");
    }
    page.on("request",req => { if (req.url().endsWith("/api/write")) writes.push(req.postDataJSON()); });
    async function run(task,item) {
        replies.push(item);
        await page.click("#ai");
        await page.waitForSelector("#aiTask");
        await page.selectOption("#aiTask",task);
        const planned = page.waitForRequest("**/api/ai/plan?provider=custom-api");
        await page.click("#startJob");
        const options = (await planned).postDataJSON();
        assert.equal(options.operation,task);
        assert.equal(options.locale,task === "lint-source" ? "" : "en");
        assert.equal(!!options.draftOnly,task === "translate");
        await page.click("#confirmJob");
        await page.locator("#dialogBody").getByText("处理完成",{exact:true}).waitFor();
        if (task === "lint-source") {
            assert.ok(await page.isVisible("#viewSourceCheck"),"The completed job must offer a shortcut to results");
            const report = await page.innerText("#dialogBody");
            assert.match(report,/一般问题/);
            assert.ok(report.includes(item.issues[0].message));
            assert.ok(report.includes(item.issues[0].suggestion));
            assert.equal(await page.locator("#runFindings b").count(),0,"Treat suggestion markup as plain text");
        }
        const refreshed = page.waitForResponse("**/api/message/**");
        if (task === "lint-source") {
            await page.click("#viewSourceCheck");
            await page.locator("#checkDetails").getByText(item.issues[0].message,{exact:true}).waitFor();
            await page.click("#dismiss");
        } else if (task === "translate") await page.click("#dismiss");
        else await page.locator("#dialogActions .primary").click();
        await refreshed;
        await page.waitForFunction(()=>!document.querySelector("#newMessage").disabled);
        assert.deepEqual(replies,[]);
        assert.equal(await page.innerText("#detailKey"),"menu.play");
    }
    await field.waitFor();
    assert.ok(!await panel.isVisible());
    await page.click("#ai");
    await page.selectOption("#aiTask","review");
    await page.click("#startJob");
    await page.waitForSelector("#jobConfirmation[open]");
    assert.equal(await page.innerText("#jobCount"),"将处理 0 条消息");
    assert.match(await page.innerText("#jobConfirmation"),/没有可校对的译文/);
    assert.ok(!await page.isVisible("#confirmJob"));
    await page.click("#cancelJobStart");
    assert.equal(await page.inputValue("#aiTask"),"review");
    await page.click("#dismiss");
    assert.equal(received,0);
    await run("translate",{text:"Start"});
    await panel.filter({hasText:"AI 初译"}).waitFor();
    assert.equal(await field.inputValue(),"Start");
    assert.equal(entry().current.state,"draft");
    assert.ok(!await use.isVisible());
    const sourceFile = path.join(suggestionProject,"messages/menu.json");
    const beforeLint = [sourceFile,file].map(read);
    await run("lint-source",{issues:[{code:"context",severity:"warning",message:"What starts?",
        suggestion:"Specify <b>new game</b> in the description."},
        {code:"platform",severity:"info",message:"Check the platform."}]});
    assert.deepEqual([sourceFile,file].map(read),beforeLint,"Source checks must leave both files unchanged");
    await run("translate",{text:"Play"});
    await use.waitFor();
    const beforeConfirm = [sourceFile,file].map(read);
    await sourceChecks(page);
    assert.deepEqual([sourceFile,file].map(read),beforeConfirm,"Confirming findings must not edit authoring data");
    assert.equal(await field.inputValue(),"Start");
    assert.equal(await page.innerText("#suggestionText"),"Play");
    assert.ok(await page.isVisible("#rows .active .ai-marker"));
    await checkSuggestionLayout();
    await page.click("#suggestionToggle");
    assert.ok(!await use.isVisible());
    await page.selectOption("#uiLanguage","ja");
    assert.ok(!await use.isVisible());
    await page.click("#suggestionToggle");
    assert.match(await use.innerText(),/訳文/);
    await page.selectOption("#uiLanguage","en");
    assert.match(await use.innerText(),/translation/i);
    await page.selectOption("#uiLanguage","zh-CN");
    await field.fill("Mine");
    await note.fill("Keep my note");
    page.once("dialog",d=>d.dismiss());
    await use.click();
    assert.equal(await field.inputValue(),"Mine");
    page.once("dialog",d=>d.accept());
    await use.click();
    assert.equal(await field.inputValue(),"Play");
    assert.equal(await note.inputValue(),"Keep my note");
    assert.equal(entry().current.text,"Start");
    assert.equal(writes.length,0);
    page.once("dialog",d=>d.accept());
    await page.click("#revert");
    assert.equal(await field.inputValue(),"Start");
    assert.equal(entry().candidate.text,"Play");
    await use.click();
    await field.fill("Play now");
    await note.fill("New game");
    await field.press("Control+s");
    await page.waitForFunction(()=>document.querySelector("#text-current").dataset.saved==="Play now");
    assert.equal(writes.length,1);
    assert.equal(writes[0].useCandidate,true);
    assert.equal(entry().candidate,undefined);
    assert.equal(entry().comment,"New game");
    assert.equal(entry().current.text,"Play now");
    assert.ok(!await panel.isVisible());
    await page.click("#filters [data-status=pending]");
    await field.waitFor();
    await run("review",{verdict:"pass",issues:[]});
    await review.waitFor();
    assert.equal(await page.innerText("#sectionTitle"),"已翻译");
    assert.equal(entry().current.state,"checked");
    assert.match(await panel.innerText(),/AI 校对通过/);
    await review.fill("My edit");
    assert.ok(!await panel.getByText("AI 校对通过").isVisible());
    assert.doesNotMatch(await panel.innerText(),/AI 初译/,"The reviewer is editing human work");
    await review.fill("Play now");
    assert.match(await panel.innerText(),/AI 校对通过/);
    // A second check of the exact same input would reuse the first reviewer reply.
    await review.fill("Launch");
    await page.click("#syncReview");
    await page.waitForFunction(()=>document.querySelector("#text-current").value==="Launch");
    const warning = {code:"tone",severity:"warning",message:"Use a verb <b>only</b>",suggestion:"Keep the tone brief"};
    await run("review",{verdict:"pass",issues:[warning]});
    await panel.getByText(warning.message,{exact:true}).waitFor();
    assert.equal(await panel.locator("b").count(),0);
    assert.ok(await page.isVisible("#rows .active .extra-flag.issues"),"Issue indicators stay on message rows");
    assert.ok((await panel.innerText()).includes(warning.suggestion));
    assert.ok(!await use.isVisible(),"Free-form feedback is not a replacement");
    await run("translate",{text:"Begin"});
    await use.waitFor();
    assert.match(await use.innerText(),/校对稿/);
    await checkSuggestionLayout();
    await page.setViewportSize({width:861,height:640});
    await page.selectOption("#uiLanguage","en");
    assert.equal(await use.innerText(),"Use");
    assert.equal(await use.getAttribute("aria-label"),"Use in review draft");
    assert.equal(await use.getAttribute("title"),"Use in review draft");
    assert.ok(await use.evaluate(node=>node.scrollWidth <= node.clientWidth + 1));
    await page.selectOption("#uiLanguage","zh-CN");
    await page.setViewportSize({width:1440,height:900});
    await page.click("#focusReview");
    await checkSuggestionLayout();
    await page.click("#focusReview");
    await use.click();
    assert.equal(await review.inputValue(),"Begin");
    assert.equal(await field.inputValue(),"Launch");
    await page.locator("#previewText").filter({hasText:"Begin"}).waitFor();
    await review.fill("Begin game");
    await page.fill("#comment","Reviewed in context");
    await page.click("#syncReview");
    await page.waitForFunction(()=>document.querySelector("#text-current").value==="Begin game");
    assert.equal(entry().current.text,"Begin game");
    assert.equal(entry().candidate,undefined);
    assert.equal(entry().comment,"Reviewed in context");
    assert.equal(writes.at(-1).useCandidate,true);
    assert.ok(await page.isVisible("#detailState .translated"));
    await panel.getByRole("button",{name:"标记已解决"}).click();
    await panel.waitFor({state:"hidden"});
    assert.equal(entry().current.issues[0].resolved,true);
    const longSuggestion = "Unused version\n".repeat(30) + "Last line";
    await run("translate",{text:longSuggestion});
    await use.waitFor();
    assert.ok(await use.evaluate(button => {
        const pane = button.closest(".preview").getBoundingClientRect();
        const actions = button.getBoundingClientRect();
        return actions.top >= pane.top && actions.bottom <= pane.bottom;
    }),"Long suggestions must leave the adoption action visible");
    assert.ok(await page.locator("#suggestionBody").evaluate(body => body.scrollHeight > body.clientHeight));
    assert.equal(await page.textContent("#suggestionText"),longSuggestion);
    const scroll = page.locator("#suggestionBody");
    await scroll.focus();
    assert.ok(await scroll.evaluate(node => node === document.activeElement),"Long AI suggestions are keyboard accessible");
    await page.keyboard.press("End");
    await page.waitForFunction(() => {
        const body = document.querySelector("#suggestionBody");
        return body.scrollTop + body.clientHeight >= body.scrollHeight - 1;
    });
    assert.ok(await page.isVisible("#applySuggestion"));
    page.once("dialog",d=>d.dismiss());
    await page.click("#rejectSuggestion");
    assert.equal(entry().candidate.text,longSuggestion);
    page.once("dialog",d=>d.accept());
    await page.click("#rejectSuggestion");
    await panel.waitFor({state:"hidden"});
    assert.equal(entry().candidate,undefined);
    assert.equal(entry().current.text,"Begin game");
    await review.fill("Proceed");
    await page.click("#syncReview");
    await page.waitForFunction(()=>document.querySelector("#text-current").value==="Proceed");
    await run("translate",{text:"Play\r\nnow"});
    await use.click();
    assert.equal(await review.inputValue(),"Play\nnow");
    await review.press("Control+Shift+Enter");
    await page.waitForSelector("#detailState .approved");
    assert.equal(entry().current.text,"Play\r\nnow","Unedited suggestions preserve their original newlines");
    assert.equal(entry().candidate,undefined);
    assert.equal(writes.at(-1).useCandidate,true);
    await run("translate",{text:"Play again"});
    await use.waitFor();
    assert.ok(await use.isDisabled(),"Reviewed text stays read-only");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    await use.click();
    await note.fill("Local note");
    execFileSync(cli,[...prefix,"translation", "edit","menu.play","--project",suggestionProject,"--locale","en",
        "--slot","candidate","--text","New file proposal","--by","fixture"]);
    await page.click("#save");
    await page.waitForSelector("#modal[open]");
    assert.match(await page.innerText("#dialogBody"),/Play again/);
    assert.match(await page.innerText("#dialogBody"),/New file proposal/);
    assert.equal(entry().candidate.text,"New file proposal");
    assert.equal(entry().current.text,"Play\r\nnow");
    await page.getByRole("button",{name:"放弃本地修改并重载"}).click();
    await panel.waitFor({state:"hidden"});
    await page.click("#proposalHint");
    await page.click("#reject");
    await page.waitForFunction(()=>document.querySelector("#proposalHint").hidden);
    await field.fill("Open");
    await page.click("#save");
    await page.waitForFunction(()=>document.querySelector("#text-current").dataset.saved==="Open");
    await run("translate",{text:"Continue playing"});
    await page.clock.install();
    await page.check("#autosave");
    await use.click();
    await note.fill("Auto-saved note");
    const delayed = await pauseResponse(page,"**/api/write");
    await page.clock.fastForward(10000);
    assert.equal((await delayed.pending).postDataJSON().useCandidate,true);
    await field.fill("Newer local wording");
    await delayed.resume();
    await panel.waitFor({state:"hidden"});
    assert.equal(entry().current.text,"Continue playing");
    assert.equal(entry().candidate,undefined);
    assert.equal(entry().comment,"Auto-saved note");
    assert.equal(await field.inputValue(),"Newer local wording");
    await page.uncheck("#autosave");
    await field.press("Control+s");
    await page.waitForFunction(()=>document.querySelector("#text-current").dataset.saved==="Newer local wording");
    assert.equal(writes.at(-1).useCandidate,undefined,"Do not adopt twice after a late save response");
    await run("translate",{text:"For the old source"});
    await use.click();
    await page.check("#autosave");
    const previous = entry();
    const beforeSourceEdit = writes.length;
    await page.click("#editSource");
    await page.fill("#definitionText","新しいゲームを開始");
    await page.click("#saveDefinition");
    await page.waitForFunction(()=>!document.querySelector("#newMessage").disabled);
    await page.clock.fastForward(11000);
    assert.equal(writes.length,beforeSourceEdit,"Do not rebase an adopted proposal on a changed source");
    assert.ok(await page.isVisible("#modal[open]"));
    assert.match(await page.innerText("#dialogBody"),/新しいゲームを開始/);
    await page.getByRole("button",{name:"保留编辑"}).click();
    await page.clock.fastForward(11000);
    assert.equal(writes.length,beforeSourceEdit);
    assert.equal(await field.inputValue(),"For the old source");
    const outdated = page.waitForResponse("**/api/write");
    await page.click("#save");
    assert.equal((await outdated).status(),409);
    assert.deepEqual(entry(),previous);
    await page.getByRole("button",{name:"放弃本地修改并重载"}).click();
    await panel.getByText(/原文或上下文已变/).waitFor();
    assert.ok(await use.isDisabled());
    await page.uncheck("#autosave");

    const broken = read(file);
    const translation = Object.values(broken.entries)[0];
    delete translation.candidate;
    translation.current.issues = [{code:"tone",message:"Invalid finding",by:"ai:checker",severity:"unknown"}];
    write(file,broken);
    await page.reload();
    await field.waitFor();
    assert.doesNotMatch(await page.innerText("#messageBar"),/undefined|Cannot read/);
    assert.equal(await panel.isVisible(),false);
    await page.click("#context");
    await page.locator("#dialogBody").filter({hasText:"E-SCHEMA"}).waitFor();
    await page.click("#dismiss");
    console.log("AI drafts, read-only source checks with suggestions, retranslation, review and editable adoption passed.");
}

async function headlessJobs(page) {
    const note = page.locator("#providerNote");
    const provider = page.locator("#aiProvider");
    const start = page.locator("#startJob");
    const record = () => Object.values(read(path.join(headlessProject,"translations/en/menu.json")).entries)[0];
    const calls = name => path.join(headlessTools,name + ".jsonl");
    const open = async () => {
        await page.click("#ai");
        await provider.waitFor();
        assert.equal(await page.locator("#previewScope").count(),0,"There is no separate scope preview step");
        assert.ok(await start.isEnabled(),"Start must be available before counting messages");
    };
    await page.waitForSelector("#text-current");
    assert.ok(await page.isVisible("#aiLogButton"),"Job logs must be accessible without opening the setup form");
    await page.click("#aiLogButton");
    await page.locator("#dialogBody").getByText("暂无 AI 作业记录").waitFor();
    await page.click("#dismiss");
    await open();
    assert.deepEqual(await page.locator("#dialogActions button").allTextContents(),["关闭","启动"]);
    assert.deepEqual(await page.locator("#aiTask option").allTextContents(),["翻译","校对","原文检查"]);
    assert.equal(await page.inputValue("#aiTask"),"translate");
    assert.equal(await provider.locator("optgroup").first().getAttribute("label"),"本机命令");
    assert.equal(await provider.inputValue(),"codex");
    assert.match(await note.innerText(),/订阅/);
    assert.match(await note.innerText(),/会话/);
    assert.doesNotMatch(await note.innerText(),/仅预览/);
    const confirmation = page.locator("#jobConfirmation[open]");
    const accept = page.locator("#confirmJob");
    const cancel = page.locator("#cancelJobStart");
    const dispatches = [];
    let counts = 0;
    page.on("request",req => {
        if (req.url().endsWith("/api/ai/start")) dispatches.push(req.postDataJSON());
        if (req.url().includes("/api/ai/plan?")) counts++;
    });
    const counting = await pauseResponse(page,"**/api/ai/plan?provider=codex");
    await start.dblclick();
    await counting.pending;
    assert.ok(await start.isDisabled());
    await counting.resume();
    await confirmation.waitFor();
    assert.equal(counts,1,"Double-clicking Start must count once");
    assert.equal(await page.innerText("#jobCount"),"将处理 1 条消息");
    for (const text of ["Codex","翻译","英语","当前消息","menu.play"]) {
        assert.ok((await confirmation.innerText()).includes(text),text);
    }
    assert.equal(await accept.innerText(),"确认");
    assert.equal(await cancel.innerText(),"取消");
    assert.ok(await cancel.evaluate(node => node === document.activeElement));
    await cancel.click();
    await page.waitForSelector("#startJob:enabled");
    assert.ok(await start.evaluate(node => node === document.activeElement),"Cancel returns focus to Start");
    assert.ok(!fs.existsSync(calls("codex")));
    await page.selectOption("#aiTask","lint-source");
    assert.ok(await start.isEnabled());
    assert.match(await page.locator(".ai-fields label").first().innerText(),/任务 · 原文/);
    await page.selectOption("#aiScope","all");
    await start.click();
    await confirmation.waitFor();
    assert.equal(await page.innerText("#jobCount"),"将处理 3 条消息","Count only eligible messages");
    assert.match(await confirmation.innerText(),/已排除 2 条/);
    assert.doesNotMatch(await confirmation.innerText(),/英语|shop\./);
    await page.keyboard.press("Escape");
    await confirmation.waitFor({state:"hidden"});
    assert.equal(await page.inputValue("#aiScope"),"all");
    assert.equal(await page.inputValue("#aiTask"),"lint-source");
    assert.deepEqual(dispatches,[]);
    await page.selectOption("#aiScope","current");
    await page.selectOption("#aiTask","translate");
    assert.match(await page.locator(".ai-fields label").first().innerText(),/任务 · 英语/);
    await provider.selectOption("claude-code");
    await start.click();
    await confirmation.waitFor();
    assert.match(await confirmation.innerText(),/Claude Code/);
    const config = read(providersFile);
    config["claude-code"].model = "new-model";
    write(providersFile,config);
    const outdated = page.waitForResponse("**/api/ai/start");
    await accept.click();
    assert.equal((await outdated).status(),409);
    await page.locator("#dialogBody .failure").waitFor();
    assert.doesNotMatch(await page.innerText("#dialogBody .failure"),/preview/i,"Do not direct the user to a removed button");
    assert.ok(await start.isEnabled());
    assert.ok(!fs.existsSync(calls("claude")));
    for (const [id,program,proposal] of [["claude-code","claude","Start"],["codex","codex","Play"]]) {
        await provider.selectOption(id);
        const planned = page.waitForResponse("**/api/ai/plan?provider="+id);
        await start.click();
        await confirmation.waitFor();
        assert.ok(!fs.existsSync(calls(program)),"Counting must not launch the provider or probe its login");
        const before = dispatches.length;
        const plan = await (await planned).json();
        const sending = await pauseResponse(page,"**/api/ai/start");
        await accept.dblclick();
        await sending.pending;
        assert.ok(await start.isDisabled());
        await sending.resume();
        await page.locator("#dialogBody").getByText("处理完成",{exact:true}).waitFor();
        assert.deepEqual(dispatches.slice(before),[{confirmation:plan.confirmation}]);
        assert.doesNotMatch(await page.innerText("#modal"),/DO-NOT-PERSIST|Local tools/);
        await page.locator("#dialogActions .primary").click();
        await page.locator("#suggestionText").filter({hasText:proposal}).waitFor();
        assert.equal(record().current.text,"Begin");
        assert.equal(record().candidate.state,"draft");
        const runs = fs.readFileSync(calls(program),"utf8").trim().split("\n").map(JSON.parse).filter(r=>!r.auth);
        assert.equal(runs.length,1,"Translation must not dispatch a second job for review");
        assert.ok(runs.every(r=>r.args.includes(id==="codex"?"--ephemeral":"--no-session-persistence")));
        if (id==="claude-code") {
            assert.ok(runs.every(r=>r.args.includes("new-model")));
            await open();
        }
    }
    await page.click("#applySuggestion");
    await page.check("#alsoReview");
    await page.click("#complete");
    await page.waitForSelector("#detailState .approved");
    assert.equal(record().current.text,"Play");
    assert.equal(record().candidate,undefined);
    fs.writeFileSync(path.join(headlessTools,"behavior"),"fail");
    await open();
    await page.selectOption("#aiTask","lint-source");
    await start.click();
    await accept.click();
    await page.locator("#runState").getByText("作业失败",{exact:true}).waitFor();
    assert.equal(await page.locator("#runProgress").getAttribute("value"),"1");
    assert.match(await page.innerText("#runSummary"),/失败 1 条/);
    const log = page.locator("#runLog");
    const output = await log.innerText();
    for (const item of ["menu.play","E-AI-CLI","退出码 9","检查登录"]) assert.ok(output.includes(item),item);
    assert.doesNotMatch(output,/SECRET-CLI|DO-NOT-PERSIST|Local tools|PRIVATE-TEST/);
    await page.check("#errorsOnly");
    assert.doesNotMatch(await log.innerText(),/检查登录/);
    assert.match(await log.innerText(),/E-AI-CLI/);
    await page.evaluate(() => Object.defineProperty(navigator,"clipboard",{configurable:true,
        value:{writeText:async value=>{window.copiedLog=value;}}}));
    await page.click("#copyRunLog");
    await page.locator("#copyRunLog").filter({hasText:"已复制"}).waitFor();
    const copied = await page.evaluate(() => window.copiedLog);
    assert.match(copied,/E-AI-CLI/);
    assert.match(copied,/退出码 9/);
    assert.doesNotMatch(copied,/SECRET-CLI|DO-NOT-PERSIST|Local tools|PRIVATE-TEST/);
    await page.click("#dismiss");
    await page.click("#aiLogButton");
    await page.waitForSelector("#jobHistory option:nth-child(3)",{state:"attached"});
    await page.selectOption("#jobHistory",{index:1});
    assert.match(await page.innerText("#runSummary"),/处理完成/);
    assert.doesNotMatch(await log.innerText(),/退出码 9/);
    await page.click("#dismiss");
    console.log("Persistent AI history, safe failure details, error filtering and log copy passed.");
    for (const [lang,tasks,group,launch,confirm,count] of [
        ["ja",["翻訳","校正","原文チェック"],"ローカルコマンド","開始","確認","1 件のメッセージを処理します"],
        ["en",["Translate","Review","Check source"],"Local command","Start","Confirm","1 message to process"],
        ["zh-CN",["翻译","校对","原文检查"],"本机命令","启动","确认","将处理 1 条消息"]
    ]) {
        await page.selectOption("#uiLanguage",lang);
        await open();
        assert.deepEqual(await page.locator("#aiTask option").allTextContents(),tasks);
        assert.equal(await provider.locator("optgroup").first().getAttribute("label"),group);
        await page.setViewportSize({width:320,height:640});
        assert.ok(await page.locator("#modal").evaluate(el=>el.scrollWidth<=el.clientWidth+1));
        assert.equal(await start.innerText(),launch);
        await start.click();
        await confirmation.waitFor();
        assert.equal(await accept.innerText(),confirm);
        assert.equal(await page.innerText("#jobCount"),count);
        assert.ok(await confirmation.evaluate(el=>el.scrollWidth<=el.clientWidth+1));
        const previous = dispatches.length;
        await page.keyboard.press("Escape");
        await confirmation.waitFor({state:"hidden"});
        await page.waitForSelector("#startJob:enabled");
        assert.equal(dispatches.length,previous,"Escape cannot reuse the previous confirmation");
        await page.click("#dismiss");
        await page.click("#aiLogButton");
        await log.filter({hasText:"E-AI-CLI"}).waitFor();
        assert.ok(await page.locator(".log-tools").evaluate(n=>n.scrollWidth<=n.clientWidth+1),"Keep copy and filter controls visible");
        assert.ok(await page.locator("#copyRunLog").evaluate(n=>n.scrollWidth<=n.clientWidth+1));
        assert.ok(await page.locator("#modal").evaluate(n=>n.scrollWidth<=n.clientWidth+1));
        assert.ok(await page.locator(".topbar").evaluate(n=>n.scrollWidth<=n.clientWidth+1));
        await page.click("#dismiss");
        await page.setViewportSize({width:1440,height:900});
    }
    assert.equal(received,0,"An explicit CLI choice must not use HTTP");
    console.log("Headless confirmation, excluded counts, double clicks, cancel, Escape, changed settings and three languages passed.");
}

async function providerJobs(page) {
    fs.writeFileSync(path.join(headlessTools,"behavior"),"ok");
    const providers = [
        ["custom-cli","自定义命令"],["custom-api","自定义 API"],
        ["chatgpt","ChatGPT"],["anthropic","Anthropic"],["google-ai","Google AI"],["openrouter","OpenRouter"]
    ];
    for (const [id,name] of providers) {
        await page.click("#ai");
        await page.selectOption("#aiTask","lint-source");
        await page.selectOption("#aiProvider",id);
        const notice = await page.innerText("#providerNote");
        assert.doesNotMatch(notice,/仅预览|接入后|fixture-only-|127\.0\.0\.1|Local tools/);
        assert.match(notice,id === "custom-cli" ? /命令/ : id === "custom-api" ? /地址/ : /API Key/);
        const before = apiDispatches.length;
        await page.click("#startJob");
        await page.waitForSelector("#jobConfirmation[open]");
        assert.ok((await page.innerText("#jobDetails")).includes(name));
        assert.equal(await page.innerText("#jobCount"),"将处理 1 条消息");
        assert.equal(apiDispatches.length,before);
        await page.click("#confirmJob");
        await page.locator("#runState").getByText("处理完成",{exact:true}).waitFor();
        await page.locator("#jobHistory option:checked").filter({hasText:name}).waitFor({state:"attached"});
        assert.doesNotMatch(await page.innerText("#modal"),/fixture-only-|127\.0\.0\.1|DO-NOT-PERSIST|Local tools/);
        await page.click("#viewSourceCheck");
        await page.locator("#checkHistory option:checked").filter({hasText:name}).waitFor({state:"attached"});
        await page.click("#dismiss");
    }
    assert.deepEqual(apiDispatches,["custom-api","chatgpt","anthropic","google-ai","openrouter"]);
    for (const [lang,custom] of [["ja","カスタムコマンド"],["en","Custom command"],["zh-CN","自定义命令"]]) {
        await page.selectOption("#uiLanguage",lang);
        await page.click("#ai");
        await page.setViewportSize({width:320,height:640});
        for (const [id] of providers) {
            await page.selectOption("#aiProvider",id);
            assert.ok(await page.locator("#modal").evaluate(n=>n.scrollWidth<=n.clientWidth+1));
            assert.doesNotMatch(await page.innerText("#providerNote"),/仅预览|プレビューのみ|Preview only|undefined/);
        }
        await page.click("#dismiss");
        await page.setViewportSize({width:1440,height:900});
        await page.click("#calibration");
        await page.locator("#checkHistory option").filter({hasText:custom}).waitFor({state:"attached"});
        await page.click("#dismiss");
    }
    console.log("All six custom and API providers, confirmation, localized activity, source checks and narrow dialogs passed.");
}

async function usableProvider(page) {
    await page.click("#ai");
    await page.waitForSelector("#aiProvider");
    assert.equal(await page.inputValue("#aiTask"),"translate");
    assert.equal(await page.inputValue("#aiProvider"),"openrouter","Skip ready services that have no translation model");
    await page.click("#dismiss");
}

async function previewProviders(page) {
    const job = page.locator("#dialogBody");
    const provider = page.locator("#aiProvider");
    await page.click("#ai");
    await page.waitForSelector("#modal[open]");
    assert.equal(await job.locator("select").count(),3,"The AI form only asks for task, scope and provider");
    assert.equal(await job.locator("input").count(),0);
    assert.doesNotMatch(await job.textContent(),/处理条件|调用上限|生成 token 预算|校对槽位/);
    assert.equal(await provider.locator("optgroup").count(),2);
    assert.deepEqual(await provider.locator("option").allTextContents(),[
        "Codex","Claude Code","自定义命令","ChatGPT","Anthropic","Google AI","OpenRouter","自定义 API"
    ]);
    await page.selectOption("#aiTask","review");
    assert.equal(await job.locator("select:visible").count(),3);
    await page.selectOption("#aiTask","translate");
    for (const id of ["codex","claude-code","custom-cli","chatgpt","anthropic","google-ai","openrouter","custom-api"]) {
        await provider.selectOption(id);
        const note = await page.innerText("#providerNote");
        assert.match(note,/仅预览/);
        assert.match(note,id === "custom-cli" ? /命令/ : ["codex","claude-code"].includes(id) ? /订阅/ : /API Key/);
        const planned = page.waitForResponse("**/api/ai/plan?provider="+id);
        await page.click("#startJob");
        const response = await planned;
        assert.equal((await response.json()).confirmation,null);
        assert.deepEqual(Object.keys(response.request().postDataJSON()).sort(),["draftOnly","dryRun","ids","locale","operation"]);
        const details = page.locator("#jobConfirmation[open]");
        await details.getByText("menu.play",{exact:true}).waitFor();
        assert.match(await details.innerText(),/仅预览/);
        assert.ok(!await page.isVisible("#confirmJob"));
        await page.click("#cancelJobStart");
    }
    assert.equal(received,0);
    await page.click("#dismiss");
    for (const [lang,label] of [["ja","カスタムコマンド"],["en","Custom command"]]) {
        await page.selectOption("#uiLanguage",lang);
        await page.click("#ai");
        await provider.waitFor();
        assert.equal(await provider.inputValue(),"custom-api");
        assert.equal(await provider.locator("option[value=custom-cli]").textContent(),label);
        await page.setViewportSize({width:320,height:640});
        assert.ok(await page.locator("#modal").evaluate(n=>n.scrollWidth <= n.clientWidth+1));
        await page.click("#dismiss");
        await page.setViewportSize({width:1440,height:900});
    }
    await page.selectOption("#uiLanguage","zh-CN");
    console.log("Unavailable providers, compact layout and zero AI dispatches passed.");
}

async function localWorkflow(page) {
    const field = page.locator("#text-current");
    const name = () => page.innerText("#detailKey");
    const active = async status => {
        await page.waitForSelector("#detailState ." + status);
        await page.waitForFunction(() => !document.querySelector("#newMessage").disabled);
        assert.equal(await name(),"menu.play");
        assert.equal(await page.innerText("#rows .active .key"),"menu.play");
    };
    const visible = async (show,hide) => {
        for (const id of show) assert.ok(await page.isVisible("#" + id),id + " must be visible");
        for (const id of hide) assert.ok(!await page.isVisible("#" + id),id + " must be hidden");
    };
    const labels = selector => page.locator(selector+" button .truncate").allTextContents();
    await active("pending");
    assert.deepEqual(await labels("#filters"),["全部消息","待翻译","已翻译","已校对"]);
    assert.deepEqual(await page.locator("#side nav").evaluateAll(nodes=>nodes.map(node=>node.id)),["filters","groups"]);
    assert.doesNotMatch(await page.innerText("#side"),/需要关注|原文已变|上下文已变|存在问题/);
    assert.equal(await page.innerText(".summary .row span"),"翻译进度");
    assert.equal(await page.innerText("#percent"),"0%");
    const file = path.join(localProject,"translations/en/menu.json");
    const currentEntry = () => Object.values(read(file).entries)[0];
    const requests = [];
    page.on("request",request => {
        if (request.url().endsWith("/api/write")) requests.push(request.postDataJSON().action);
    });
    const note = page.locator("#comment");
    const check = page.locator("#alsoReview");
    assert.ok(await note.isEditable());
    assert.equal(await note.inputValue(),"");
    await check.check();
    await page.click("#next");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
    assert.ok(!await check.isChecked(),"Completing a review is specific to the selected message");
    await page.click("#filters [data-status=pending]");
    await active("pending");
    assert.ok(!await page.isVisible("#filterBar"),"Avoid repeating the status as a separate filter line");
    await page.click("#clearStatus");
    await active("pending");
    assert.equal(await page.innerText("#sectionTitle"),"全部消息");
    await page.click("#filters [data-status=pending]");
    await active("pending");
    await visible(["clearTranslation","save","complete","alsoReview","autosave"],["approve","reopen","text-review","syncReview"]);
    assert.equal(await page.innerText("#complete"),"完成翻译");
    const comment = "UI button · 開始\nKeep {literal} <b>text</b>";
    await note.fill(comment);
    await field.fill("Start playing");
    await page.click("#complete");
    await active("translated");
    assert.deepEqual(requests,["complete-translation"]);
    assert.equal(currentEntry().current.text,"Start playing");
    assert.equal(currentEntry().comment,comment);
    assert.ok(await page.isVisible("#rows .active .comment-marker"));
    assert.equal(await page.innerText("#sectionTitle"),"已翻译");
    assert.equal(await page.innerText("#percent"),"20%");
    await visible(["text-review","syncReview","clearTranslation","approve","save","comment"],["complete","alsoReview","autosave","reopen","reviewedHint"]);
    const review = page.locator("#text-review");
    assert.equal(await review.inputValue(),"Start playing");
    assert.ok(await review.isEditable());
    assert.ok(!await field.isEditable());
    assert.ok(await page.isDisabled("#syncReview"));
    assert.equal(await note.inputValue(),comment);
    assert.ok(await note.isEditable());
    const submitted = currentEntry().current;
    await note.fill("Check punctuation");
    for (const lang of ["en","ja","zh-CN"]) {
        await page.selectOption("#uiLanguage",lang);
        assert.equal(await note.inputValue(),"Check punctuation");
        assert.equal(await note.getAttribute("aria-label"),{en:"Comment",ja:"コメント","zh-CN":"注释"}[lang]);
        for (const width of [320,390,900]) {
            await page.setViewportSize({width,height:720});
            const tops = await page.locator(".translation-actions button:visible").evaluateAll(nodes =>
                nodes.map(button => Math.round(button.getBoundingClientRect().top)));
            assert.equal(new Set(tops).size,1,"Keep review actions together at " + width + " in " + lang);
            assert.ok(await note.isEditable());
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        }
        await page.setViewportSize({width:1440,height:900});
    }
    await note.press("Control+s");
    await page.waitForFunction(() => document.querySelector("#comment").dataset.saved === "Check punctuation");
    await active("translated");
    assert.deepEqual(currentEntry().current,submitted,"Comment-only save must not withdraw translation completion");
    await proofread(page,currentEntry);
    await proofreadingConflict(page,file);
    await active("translated");
    assert.equal(await page.innerText("#percent"),"20%");
    assert.equal(await page.innerText("#sectionTitle"),"已翻译");
    await note.fill("Reviewed for the menu");
    assert.ok(!await field.isEditable());
    await page.locator("#rows .active .cell").last().dblclick();
    assert.equal(await page.locator("#rows .cell input").count(),0);
    assert.equal(await page.innerText("#approve"),"完成校对");
    await page.click("#approve");
    await active("approved");
    assert.equal(await page.innerText("#sectionTitle"),"已校对");
    assert.equal(await page.innerText("#percent"),"20%");
    await visible(["clearTranslation","reopen","save","comment"],["approve","complete","alsoReview","autosave","text-review","syncReview"]);
    assert.equal(currentEntry().comment,"Reviewed for the menu");
    assert.ok(await note.isEditable());
    const reviewed = currentEntry().current;
    await note.fill("Looks good");
    await page.click("#save");
    await page.waitForFunction(() => document.querySelector("#comment").dataset.saved === "Looks good");
    await active("approved");
    assert.deepEqual(currentEntry().current,reviewed,"A note cannot invalidate a seal");
    await note.fill("Please use an imperative");
    assert.ok(!await field.isEditable());
    await page.click("#reopen");
    await active("pending");
    assert.equal(await field.inputValue(),"Start the game");
    assert.equal(await note.inputValue(),"Please use an imperative");
    assert.equal(currentEntry().comment,"Please use an imperative");
    assert.ok(await field.isEditable());
    assert.equal(await page.innerText("#sectionTitle"),"待翻译");
    assert.equal(currentEntry().current.state,"draft");
    assert.equal(currentEntry().current.seal,undefined);
    await check.check();
    await field.fill("Play");
    await note.fill("Edited together");
    await field.press("Control+s");
    await page.waitForFunction(() => document.querySelector("#text-current").dataset.saved === "Play");
    assert.equal(currentEntry().current.state,"draft");
    assert.ok(await check.isChecked());
    assert.equal(currentEntry().comment,"Edited together");
    assert.equal(await page.innerText("#sectionTitle"),"待翻译");
    assert.equal(await page.innerText("#editState"),"已暂存");
    assert.equal(await page.innerText("#percent"),"0%");
    assert.equal(await page.innerText("#complete"),"完成并校对");
    const before = requests.length;
    await field.fill("Final text");
    await note.fill("Direct review");
    await page.click("#complete");
    await active("approved");
    assert.deepEqual(requests.slice(before),["complete-and-approve"]);
    assert.equal(currentEntry().current.text,"Final text");
    assert.equal(currentEntry().comment,"Direct review");
    for (const status of ["approved","translated","pending"]) {
        if (status === "translated") {
            assert.ok(!await check.isChecked());
            await field.press("Control+Shift+Enter");
            await active("translated");
            assert.ok(!await page.isVisible("#reopen"));
            assert.equal(await field.inputValue(),"Play");
        }
        await active(status);
        await page.click("#clearTranslation");
        await page.locator("#dialogBody").filter({hasText:"menu.play"}).waitFor();
        await page.keyboard.press("Escape");
        assert.ok(currentEntry().current);
        await page.click("#clearTranslation");
        await page.locator("#dialogActions").getByRole("button",{name:"清空译文",exact:true}).click();
        await active("pending");
        assert.equal(await page.innerText("#percent"),"0%");
        assert.equal(await field.inputValue(),"");
        assert.equal(currentEntry().current,undefined);
        assert.equal(await note.inputValue(),"Direct review","Clearing the translation keeps the review note");
        await visible(["save","useSource","complete","alsoReview","autosave","comment"],["clearTranslation","reopen","approve"]);
        assert.ok(await page.isDisabled("#complete"),"A note alone does not count as a translation");
        if (status === "pending") {
            await note.fill("Awaiting translation");
            await note.press("Control+s");
            await page.waitForFunction(() => document.querySelector("#comment").dataset.saved === "Awaiting translation");
            assert.equal(currentEntry().current,undefined);
            assert.equal(await page.innerText("#sectionTitle"),"待翻译");
            await field.fill("Play");
            await note.fill("First submission");
            const start = requests.length;
            await page.click("#complete");
            await active("translated");
            assert.deepEqual(requests.slice(start),["complete-translation"]);
            assert.equal(currentEntry().comment,"First submission");
            await review.fill("Play now");
            await note.fill("Direct review");
            const approving = requests.length;
            await review.press("Control+Shift+Enter");
            await active("approved");
            assert.deepEqual(requests.slice(approving),["complete-and-approve"]);
            assert.equal(currentEntry().current.text,"Play now");
            assert.equal(currentEntry().current.state,"approved");
            assert.equal(currentEntry().comment,"Direct review");
            await page.click("#reopen");
        } else {
            await field.fill("Play");
            await page.click("#save");
        }
        await active("pending");
        assert.equal(await page.innerText("#percent"),"0%");
        assert.equal(currentEntry().current.origin,"human:local");
    }
    await page.click("#filters [data-status=all]");
    await active("pending");
    await page.click("#complete");
    await active("translated");
    await field.press("Control+Shift+Enter");
    await active("approved");
    assert.equal(await page.innerText("#sectionTitle"),"全部消息");
    await page.click("#reopen");
    await active("pending");
    await page.selectOption("#locale","ja");
    await page.waitForSelector("#detailState .source");
    await visible([],["clearTranslation","reopen","approve","save","autosave","complete","alsoReview","comment","text-review","syncReview"]);
    await page.selectOption("#locale","en");
    await active("pending");
    await page.selectOption("#searchField","translation");
    await page.fill("#query","Play");
    await page.waitForFunction(() => document.querySelector("#total").textContent === "1");
    await field.fill("Begin game");
    await page.click("#save");
    await page.locator("#rows .active .cell").filter({hasText:"Begin game"}).waitFor();
    await active("pending");
    assert.equal(await page.inputValue("#query"),"","Remove a search only when the saved text stops matching it");
    await page.click("#resetFilters");
    await active("pending");
    assert.equal(await note.inputValue(),"Direct review");
    await note.fill("");
    await page.click("#save");
    await page.waitForFunction(() => document.querySelector("#comment").dataset.saved === "");
    assert.equal(currentEntry().comment,undefined);
    assert.ok(!await page.isVisible("#rows .active .comment-marker"));
    console.log("Three stages, merged pending queue, shared notes, direct review and return with feedback passed.");
}

async function proofread(page,entry) {
    const original = entry();
    const current = page.locator("#text-current");
    const review = page.locator("#text-review");
    const sync = page.locator("#syncReview");
    const note = page.locator("#comment");
    const saved = async text => {
        await page.waitForFunction(value => document.querySelector("#text-current").value === value &&
            !document.querySelector("#newMessage").disabled,text);
        assert.equal(await review.inputValue(),text);
        assert.ok(await sync.isDisabled());
        assert.equal(entry().current.text,text);
        assert.ok(await page.isVisible("#detailState .translated"));
        assert.ok((await page.innerText("#rows .active")).includes(text));
    };
    await review.fill("Try again");
    await page.locator("#previewText").filter({hasText:"Try again"}).waitFor();
    assert.equal(await current.inputValue(),"Start playing");
    assert.deepEqual(entry(),original);
    assert.ok(await page.isDisabled("#clearTranslation"));
    page.once("dialog",dialog => dialog.dismiss());
    await page.click("#refresh");
    assert.equal(await review.inputValue(),"Try again");
    await note.fill("Check this");
    for (const lang of ["ja","en","zh-CN"]) {
        await page.selectOption("#uiLanguage",lang);
        assert.equal(await review.inputValue(),"Try again");
        assert.equal(await note.inputValue(),"Check this");
        assert.equal(await review.getAttribute("aria-label"),{ja:"校正案",en:"Review draft","zh-CN":"校对稿"}[lang]);
        for (const width of [320,681,900,1440]) {
            await page.setViewportSize({width,height:768});
            const before = await current.boundingBox(), after = await review.boundingBox();
            if (width > 680) {
                assert.ok(after.x >= before.x + before.width,"Proofread beside the original");
                assert.ok(Math.abs(before.y - after.y) < 1,"Align both texts on desktop in " + lang);
            } else {
                assert.ok(after.y >= before.y + before.height,"Stack the fields on phones");
            }
            assert.ok(await sync.isEnabled());
            assert.ok(await sync.evaluate(button => button.scrollWidth <= button.clientWidth + 1));
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        }
    }
    await page.setViewportSize({width:1440,height:900});
    await page.click("#focusReview");
    assert.ok(await review.evaluate(node => document.activeElement === node));
    assert.ok((await review.boundingBox()).x > (await current.boundingBox()).x);
    await page.click("#focusReview");
    page.once("dialog",dialog => dialog.accept());
    await page.click("#revert");
    assert.equal(await review.inputValue(),"Start playing");
    assert.equal(await note.inputValue(),"Check punctuation");
    await review.fill("Bad {");
    await note.fill("Use a verb");
    await page.locator("#patternError").filter({hasText:"E-SYNTAX"}).click();
    assert.ok(await review.evaluate(node => document.activeElement === node && node.selectionStart > 0));
    const invalid = page.waitForResponse("**/api/write");
    await sync.click();
    assert.equal((await invalid).status(),422);
    await page.waitForFunction(() => !document.querySelector("#newMessage").disabled);
    assert.equal(await review.inputValue(),"Bad {");
    assert.equal(await note.inputValue(),"Use a verb");
    assert.deepEqual(entry(),original,"A failed sync must not save either input");
    await review.fill("Start game");
    const pending = await pauseResponse(page,"**/api/write");
    await sync.click();
    const request = (await pending.pending).postDataJSON();
    assert.equal(request.action,"complete-translation");
    assert.equal(request.text,"Start game");
    assert.equal(request.comment,"Use a verb");
    assert.ok(await sync.isDisabled() && await page.isDisabled("#approve"));
    assert.equal(await page.innerText("#editState"),"正在保存…","Show progress while the review write is outstanding");
    assert.ok(!await review.isEditable());
    await pending.resume();
    await saved("Start game");
    assert.equal(entry().comment,"Use a verb");
    await review.fill("Start the game");
    await review.press("Control+s");
    await saved("Start the game");
    console.log("Side-by-side proofreading, focused editing, live preview, atomic sync and retained stage passed.");
}

async function proofreadingConflict(page,file) {
    const review = page.locator("#text-review");
    await review.fill("Local correction");
    await page.fill("#comment","Use this for new games");
    const disk = read(file);
    Object.values(disk.entries)[0].comment = "An external note";
    write(file,disk);
    await page.click("#approve");
    await page.waitForSelector("#modal[open]");
    assert.match(await page.innerText("#dialogBody"),/Local correction/);
    assert.match(await page.innerText("#dialogBody"),/An external note/);
    assert.deepEqual(read(file),disk,"A concurrent comment must block approval of the new text");
    await page.getByRole("button",{name:"保留编辑"}).click();
    await review.fill("Latest correction");
    await page.evaluate(() => {
        Object.defineProperty(navigator,"clipboard",{configurable:true,value:{writeText:async text => { window.recovery = text; }}});
    });
    await page.click("#messageBar button");
    await page.getByRole("button",{name:"复制本地编辑"}).click();
    assert.equal(await page.evaluate(() => window.recovery),"Latest correction\n\n注释\nUse this for new games");
    await page.getByRole("button",{name:"放弃本地修改并重载"}).click();
    await page.waitForFunction(() => document.querySelector("#comment").value === "An external note");
    assert.equal(await review.inputValue(),"Start the game");
}

async function autosave(page) {
    const file = path.join(localProject,"translations/en/menu.json");
    const saved = () => Object.values(read(file).entries)[0].current.text;
    const note = page.locator("#comment");
    const savedNote = () => Object.values(read(file).entries)[0].comment;
    const field = page.locator("#text-current");
    const checkbox = page.locator("#autosave");
    const advance = (ms=10000) => page.clock.fastForward(ms);
    const writes = [];
    page.on("request", request => {
        if (request.url().endsWith("/api/write")) writes.push(request.postDataJSON());
    });
    const wouldWarn = () => page.evaluate(() => {
        const event = new Event("beforeunload",{cancelable:true});
        window.dispatchEvent(event);
        return event.defaultPrevented;
    });
    const idle = () => page.waitForFunction(() => !document.querySelector("#newMessage").disabled);
    async function completed(text) {
        await page.waitForFunction(value => document.querySelector("#text-current").dataset.saved === value,text);
        await idle();
        assert.equal(saved(),text);
    }
    assert.ok(await checkbox.isVisible(),"A pending message offers ten-second autosave");
    assert.ok(!await checkbox.isChecked(),"Autosave is opt-in");
    await page.clock.install({time:new Date("2026-01-01T00:00:00Z")});
    await page.reload();
    await field.waitFor();
    await page.click("#filters [data-status=pending]");
    await page.waitForFunction(() => document.querySelector("#sectionTitle").textContent === "待翻译");
    await field.waitFor();
    await page.clock.pauseAt(new Date("2026-01-01T00:01:00Z"));
    await note.fill("First note");
    assert.equal(await wouldWarn(),true,"A note alone requires an unsaved warning");
    await field.fill("First edit");
    await advance();
    assert.equal(saved(),"Begin game");
    assert.equal(writes.length,0);
    assert.equal(await wouldWarn(),true);
    for (const navigate of [
        () => page.click("#next"),
        () => page.click("#filters [data-status=approved]"),
        () => page.selectOption("#locale","ja"),
        () => page.click("#refresh")
    ]) {
        const confirmation = page.waitForEvent("dialog");
        const leaving = navigate();
        const dialog = await confirmation;
        assert.match(dialog.message(),/未保存/);
        await dialog.dismiss();
        await leaving;
        assert.equal(await field.inputValue(),"First edit");
        assert.equal(await page.inputValue("#locale"),"en");
    }
    await page.check("#alsoReview");
    await checkbox.check();
    await advance(9999);
    assert.equal(writes.length,0);
    const first = await pauseResponse(page,"**/api/write");
    await advance(1);
    await first.pending;
    assert.equal(writes[0].text,"First edit");
    assert.equal(writes[0].comment,"First note");
    await note.fill("Keep newer feedback");
    assert.ok(await field.isEditable(),"Keep typing while a timed save is running");
    await field.fill("Newer edit");
    await field.evaluate(node => node.setSelectionRange(2,5));
    await advance();
    assert.equal(writes.length,1,"Do not overlap saves");
    assert.equal(await wouldWarn(),true);
    await first.resume(false);
    await completed("First edit");
    assert.equal(writes[0].action,"save");
    assert.equal(savedNote(),"First note");
    assert.equal(await note.inputValue(),"Keep newer feedback");
    assert.equal(Object.values(read(file).entries)[0].current.state,"draft","A timed save cannot approve a message");
    assert.equal(await field.inputValue(),"Newer edit");
    assert.deepEqual(await field.evaluate(node => [document.activeElement === node,node.selectionStart,node.selectionEnd]),[true,2,5]);
    assert.equal(await wouldWarn(),true);
    await advance();
    await completed("Newer edit");
    assert.equal(savedNote(),"Keep newer feedback");
    assert.notEqual(writes[0].edit,writes[1].edit,"The next save uses the verified replacement token");
    assert.equal(await wouldWarn(),false);
    assert.equal(await page.innerText("#editState"),"已自动保存");
    // A delayed watcher notification can carry a different event number for identical project inputs.
    await page.route("**/api/version",route => route.fulfill({json:{version:-2}}),{times:1});
    const duplicate = await pauseResponse(page,"**/api/page?**");
    await advance();
    await duplicate.pending;
    await duplicate.resume(false);
    assert.ok(!await page.isVisible("#messageBar"),"Saving must not produce an external-change warning");
    assert.equal(writes.length,2,"An unchanged message needs no write");
    // Firefox implements fill() as a complete IME session. Keep the composition open across the tick.
    await field.evaluate(node => {
        node.dispatchEvent(new CompositionEvent("compositionstart",{bubbles:true}));
        node.value = "Composing";
        node.dispatchEvent(new InputEvent("input",{bubbles:true,isComposing:true,inputType:"insertCompositionText"}));
    });
    await advance();
    assert.equal(writes.length,2,"Do not commit IME composition");
    await field.evaluate(node => node.dispatchEvent(new CompositionEvent("compositionend",{bubbles:true})));
    await field.fill("Committed");
    await advance();
    await completed("Committed");
    await page.selectOption("#searchField","translation");
    await field.waitFor();
    await page.fill("#query","Committed");
    await advance(200);
    await page.waitForFunction(() => document.querySelector("#total").textContent === "1");
    await field.waitFor();
    await page.locator("#rows .active .cell").last().dblclick();
    const inline = page.locator("#rows .cell input");
    await inline.fill("Inline");
    await advance();
    await completed("Inline");
    assert.equal(await inline.inputValue(),"Inline");
    assert.ok(await inline.evaluate(node => node === document.activeElement));
    await inline.press("Enter");
    await page.locator("#rows .active .cell").filter({hasText:"Inline"}).waitFor();
    assert.equal(await page.inputValue("#query"),"");
    assert.equal(await page.innerText("#total"),"5");
    assert.equal(await page.locator("#rows .data-row").count(),5,"Release the deferred result window on blur");
    await page.locator("#head input").check();
    assert.equal(await page.locator("#rows input:checked").count(),5,"Selection uses the new rows");
    await page.locator("#head input").uncheck();
    await note.fill("Never save with invalid text");
    await field.fill("Bad {");
    const failed = page.waitForResponse("**/api/write");
    await advance();
    assert.equal((await failed).status(),422);
    await idle();
    assert.equal(await field.inputValue(),"Bad {");
    assert.equal(savedNote(),"Keep newer feedback");
    assert.equal(saved(),"Inline");
    assert.equal(await wouldWarn(),true);
    const afterError = writes.length;
    await advance();
    assert.equal(writes.length,afterError,"Invalid input is retried only after an edit");
    await field.fill("Corrected");
    await advance();
    await completed("Corrected");
    await page.locator("#rows .active .cell").last().dblclick();
    await inline.fill("Click another row");
    await advance();
    await completed("Click another row");
    await page.locator("#rows .key").filter({hasText:"shop.buy_confirm"}).click();
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
    // WebKit can cancel the selected row's in-flight preview when this page reloads.
    await page.locator("#previewText").filter({hasText:"[confirm] Buy "}).waitFor();
    await page.reload();
    await checkbox.waitFor();
    assert.equal(saved(),"Click another row","Keep the completed save across reload");
    assert.ok(await checkbox.isChecked(),"Autosave preference survives a reload");
    await field.fill("Local after reload");
    await note.fill("Local note before conflict");
    const disk = read(file);
    Object.values(disk.entries)[0].current.text = "Outside change";
    Object.values(disk.entries)[0].comment = "Note on disk";
    write(file,disk);
    const conflict = await pauseResponse(page,"**/api/write");
    await advance();
    await conflict.pending;
    await field.fill("Latest local edit");
    await note.fill("Newest local note");
    await conflict.resume(false);
    await page.waitForSelector("#modal[open]");
    assert.match(await page.innerText("#dialogBody"),/Latest local edit/);
    assert.match(await page.innerText("#dialogBody"),/Outside change/);
    assert.match(await page.innerText("#dialogBody"),/Note on disk/);
    assert.match(await page.innerText("#dialogBody"),/Newest local note/);
    await page.getByRole("button",{name:"保留编辑"}).click();
    const conflicted = writes.length;
    await advance();
    assert.equal(writes.length,conflicted,"A conflict pauses autosave");
    assert.equal(saved(),"Outside change");
    assert.equal(await field.inputValue(),"Latest local edit");
    await field.fill("Edited after comparison");
    await note.fill("Feedback after comparison");
    await page.evaluate(() => {
        Object.defineProperty(navigator,"clipboard",{value:{writeText:async text => { window.recovery = text; }}});
    });
    await page.click("#messageBar button");
    const comparison = await page.innerText("#dialogBody");
    await page.getByRole("button",{name:"复制本地编辑"}).click();
    assert.equal(await page.evaluate(() => window.recovery),"Edited after comparison\n\n注释\nFeedback after comparison",
        "Copy must use both live inputs after the user continues editing");
    assert.match(comparison,/Edited after comparison/);
    assert.match(comparison,/Feedback after comparison/);
    assert.doesNotMatch(comparison,/Latest local edit/);
    await page.getByRole("button",{name:"放弃本地修改并重载"}).click();
    await completed("Outside change");
    assert.equal(await note.inputValue(),"Note on disk");
    await checkbox.uncheck();
    await note.fill("Disabled");
    await advance();
    assert.equal(writes.length,conflicted,"Disabling stops future saves");
    assert.equal(await wouldWarn(),true);
    const closing = page.waitForEvent("dialog");
    const attempt = page.close({runBeforeUnload:true});
    const warning = await closing;
    assert.equal(warning.type(),"beforeunload");
    await warning.dismiss();
    await attempt;
    assert.equal(await note.inputValue(),"Disabled");
    await checkbox.check();
    const selection = await pauseResponse(page,"**/api/message/**");
    page.once("dialog",dialog => dialog.accept());
    await page.click("#next");
    await selection.pending;
    await advance();
    await selection.resume(false);
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
    assert.equal(saved(),"Outside change");
    assert.equal(await wouldWarn(),false);
    assert.equal(writes.length,conflicted,"Discarded text must not be saved during navigation");
    console.log("Timed saves, IME, inline focus, concurrent typing, failure, conflict, close warning and navigation passed.");
}

async function protectedProposal(page) {
    const file = path.join(localProject,"translations/en/shop.json");
    const saved = () => Object.values(read(file).entries).find(entry => entry.key === "shop.buy_confirm");
    const original = saved().candidate;
    const field = page.locator("#text-current");
    assert.equal(await page.locator("#workFields textarea").count(),1);
    assert.equal(await page.locator("#text-candidate,#filters [data-status=candidate]").count(),0);
    assert.ok(!await page.isVisible("#aiResults"),"Do not label a human candidate as AI");
    const text = (await field.inputValue()).replaceAll("Buy","Purchase");
    await field.fill(text);
    await page.clock.fastForward(10000);
    await page.waitForFunction(expected => document.querySelector("#text-current").dataset.saved === expected,text);
    assert.equal(saved().current.text,text);
    assert.deepEqual(saved().candidate,original);
    await page.click("#proposalHint");
    assert.equal(await page.textContent("#proposalText"),original.text);
    await page.click("#dismiss");
    await page.click("#complete");
    const review = page.locator("#text-review");
    await review.waitFor();
    const count = page.getByLabel("count",{exact:true});
    await count.fill("12");
    assert.equal(await review.inputValue(),text);
    await review.fill("");
    await page.selectOption("#insert","{$count}");
    assert.equal(await review.inputValue(),"{$count}");
    assert.equal(await field.inputValue(),text);
    const corrected = text.replaceAll("Purchase","Order");
    await review.fill(corrected);
    await page.clock.fastForward(10000);
    await page.locator("#previewText").filter({hasText:"Order 12 items"}).waitFor();
    assert.equal(saved().current.text,text,"Pending autosave must not sync a review draft");
    await page.click("#syncReview");
    await page.waitForFunction(expected => document.querySelector("#text-current").value === expected,corrected);
    assert.equal(await count.inputValue(),"12","Syncing a correction must preserve the reviewer's example value");
    await page.locator("#previewText").filter({hasText:"Order 12 items"}).waitFor();
    assert.equal(saved().current.text,corrected);
    assert.deepEqual(saved().candidate,original);
    await review.fill(text);
    await page.fill("#comment","Recheck the new source");
    await page.click("#editSource");
    const source = page.locator("#definitionText");
    await source.waitFor();
    await source.fill(await source.inputValue() + "！");
    await page.click("#saveDefinition");
    await page.waitForSelector("#detailState .pending");
    assert.equal(await field.inputValue(),text,"Keep the reviewer's work when a changed source makes the translation stale");
    assert.equal(await page.inputValue("#comment"),"Recheck the new source");
    assert.ok(!await review.isVisible());
    assert.deepEqual(saved().candidate,original);
    page.once("dialog",dialog => dialog.accept());
    await page.click("#revert");
    console.log("Proposals survived timed saves and review sync. Changed sources retained the review draft.");
}

async function preserveLineBreaks(page) {
    const file = path.join(localProject,"translations/en/test.json");
    const current = () => Object.values(read(file).entries).find(entry => entry.key === "test.literal").current;
    const original = current().text;
    assert.ok(original.includes("\r\n"));
    await page.locator("#rows .key").filter({hasText:"test.literal"}).click();
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "test.literal");
    assert.equal(await page.inputValue("#text-current"),original.replaceAll("\r\n","\n"));
    for (const review of [false,true]) {
        if (review) await page.check("#alsoReview");
        const request = page.waitForRequest("**/api/write");
        await page.click("#complete");
        await page.waitForSelector("#detailState ." + (review ? "approved" : "translated"));
        assert.equal(current().text,original,"Submitting untouched text must preserve the original line breaks");
        assert.equal((await request).postDataJSON().text,undefined,"An unchanged submission uses the captured text");
        if (!review) {
            const before = current();
            await page.fill("#comment","Keep line endings");
            await page.click("#save");
            await page.waitForFunction(() => document.querySelector("#comment").dataset.saved === "Keep line endings");
            assert.deepEqual(current(),before);
            await page.click("#approve");
            await page.waitForSelector("#detailState .approved");
            assert.equal(current().text,original,"Approval without corrections must keep the captured line breaks");
        }
        await page.click("#reopen");
        await page.waitForSelector("#detailState .pending");
    }
    console.log("Both completion paths preserved untouched CRLF text.");
}

async function exchangeFiles(page) {
    const source = path.join(root,"samples/Import/messages.json");
    const translation = path.join(root,"samples/Import/translations.en.json");
    const saved = path.join(exchangeProject,"translations/en/inventory.json");
    const messages = path.join(exchangeProject,"messages/inventory.json");
    const report = page.locator("#importReport");
    const confirm = page.locator("#commitImport");
    const file = page.locator("#upload");
    const open = () => page.click("#importFile");
    const dismiss = () => page.click("#dismiss");
    await page.waitForSelector("#startProject");
    assert.deepEqual(await page.locator(".toolbar button#importFile,.toolbar button#exportFile").allInnerTexts(),["导入","导出"]);
    assert.ok(await page.isEnabled("#importFile"),"The first JSON file can initialize the message list");
    await open();
    assert.equal(await file.getAttribute("accept"),".json,.xlsx");
    assert.match(await page.innerText("#modal"),/XLSX/);
    assert.ok(await confirm.isDisabled());
    await file.setInputFiles({name:"wrong.xlsx",mimeType:"application/octet-stream",buffer:Buffer.from("PK")});
    await report.getByText(/E-XLSX/).waitFor();
    assert.ok(await confirm.isDisabled());
    await file.setInputFiles({name:"wrong.csv",mimeType:"text/csv",buffer:Buffer.from("Key,Translation")});
    await report.locator(".error").waitFor();
    assert.ok(await confirm.isDisabled());
    await file.setInputFiles({name:"wrong.json",mimeType:"application/json",buffer:Buffer.from("{}")});
    await report.getByText(/E-SCHEMA/).waitFor();
    assert.ok(await confirm.isDisabled());
    const preview = await pauseResponse(page,"**/api/import?**");
    await file.setInputFiles(source);
    await preview.pending;
    await file.setInputFiles([]);
    await preview.resume();
    assert.ok(await confirm.isDisabled(),"A superseded preview must not enable confirmation");
    assert.equal(await report.innerText(),"");
    await file.setInputFiles(source);
    await page.waitForSelector("#commitImport:enabled");
    assert.match(await report.innerText(),/inventory.open/);
    assert.ok(!fs.existsSync(messages),"Preview must be read only");
    await confirm.click();
    await report.getByText(/已导入 2/).waitFor();
    await dismiss();
    await page.waitForSelector("#rows .data-row");
    assert.equal(await page.innerText("#total"),"2");
    assert.deepEqual(read(messages),read(source));
    await open();
    await file.setInputFiles(translation);
    await page.waitForSelector("#commitImport:enabled");
    assert.match(await report.innerText(),/英语/);
    assert.ok(!fs.existsSync(saved));
    const config = path.join(exchangeProject,"loc.json");
    fs.appendFileSync(config,"\n");
    await confirm.click();
    await report.getByText(/E-CONFLICT/).waitFor();
    assert.ok(!fs.existsSync(saved));
    await page.click("#retryImport");
    await page.waitForSelector("#commitImport:enabled");
    await confirm.click();
    await report.getByText(/已导入 2/).waitFor();
    await dismiss();
    await page.waitForFunction(() => document.getElementById("text-current")?.value === "Open inventory");
    assert.equal(await page.inputValue("#comment"),"Use the same wording as the shortcut hint.");
    assert.equal(Object.values(read(saved).entries)[0].current.state,"draft");
    const listing = await pauseResponse(page,"**/api/export/files");
    await page.click("#exportFile");
    await listing.pending;
    await page.click("#exportXlsx");
    const writing = await pauseResponse(page,"**/api/export?**");
    const pendingDownload = page.waitForEvent("download");
    await page.click("#downloadExport");
    await writing.pending;
    await listing.resume();
    const staysBusy = await page.isDisabled("#downloadExport");
    await writing.resume();
    await pendingDownload;
    assert.ok(staysBusy,"A delayed file list must not unlock a second download");
    await dismiss();
    await page.fill("#text-current","Unsaved draft");
    await open();
    const addition = {schemaVersion:1,namespace:"extra",messages:{start:{text:"Start"}}};
    const extra = {name:"extra.json",mimeType:"application/json",buffer:Buffer.from(JSON.stringify(addition))};
    await file.setInputFiles(extra);
    await report.getByText(/可导入 1/).waitFor();
    assert.ok(await confirm.isDisabled());
    assert.match(await page.innerText("#modal"),/未保存/);
    await dismiss();

    async function download(name) {
        const event = page.waitForEvent("download");
        await page.click("#downloadExport");
        const item = await event;
        assert.equal(item.suggestedFilename(),name);
        const result = path.join(work,name);
        await item.saveAs(result);
        return result;
    }
    await page.click("#exportFile");
    await page.waitForSelector("#jsonFile:enabled");
    assert.match(await page.innerText("#dialogBody"),/未保存/);
    assert.match(await page.innerText("#dialogBody"),/全部语言|所有语言/);
    const archive = await download("locc-project.zip");
    if (process.env.LOCC_XLSX_PYTHON) {
        execFileSync(process.env.LOCC_XLSX_PYTHON,["-c",[
            "import sys,zipfile,pathlib",
            "with zipfile.ZipFile(sys.argv[1]) as archive:",
            "    assert sorted(archive.namelist())==['loc.json','messages/inventory.json','translations/en/inventory.json']",
            "    for file in archive.namelist(): assert archive.read(file)==(pathlib.Path(sys.argv[2])/file).read_bytes()"
        ].join("\n"),archive,exchangeProject]);
    }
    await page.selectOption("#jsonFile","translations/en/inventory.json");
    const json = await download("inventory.json");
    assert.deepEqual(fs.readFileSync(json),fs.readFileSync(saved));
    assert.doesNotMatch(fs.readFileSync(json,"utf8"),/Unsaved draft/);
    await page.click("#exportXlsx");
    await page.selectOption("#workbookScope","inventory");
    const workbook = await download("locc-inventory-en.xlsx");
    await dismiss();
    assert.equal(await page.inputValue("#text-current"),"Unsaved draft");
    await open();
    await file.setInputFiles(workbook);
    await report.getByText(/未改动 2/).waitFor();
    assert.match(await report.innerText(),/英语/);
    assert.doesNotMatch(await report.innerText(),/undefined/);
    assert.ok(await confirm.isDisabled());
    await dismiss();
    await page.fill("#text-current","Open inventory");
    await page.selectOption("#locale","ja");
    await page.waitForSelector("#detailState .source");
    await open();
    await file.setInputFiles(workbook);
    await report.getByText(/未改动 2/).waitFor();
    assert.match(await report.innerText(),/英语/,"The workbook sets its target independently of the editor");
    await dismiss();
    assert.equal(await page.inputValue("#locale"),"ja");
    await page.selectOption("#locale","en");
    await page.waitForSelector("#detailState .pending");
    await open();
    await file.setInputFiles(json);
    await report.getByText(/未改动 2/).waitFor();
    assert.ok(await confirm.isDisabled());
    await dismiss();
    await page.click("#remarks");
    await page.fill("#dialogBody input","Preserve this correction note");
    await page.getByRole("button",{name:"应用到本次编辑"}).click();
    await open();
    await file.setInputFiles(extra);
    await report.getByText(/可导入 1/).waitFor();
    assert.ok(await confirm.isDisabled(),"Import refresh must not discard an unsaved review note");
    assert.match(await page.innerText("#modal"),/未保存的修正说明/);
    await dismiss();
    await page.click("#remarks");
    assert.equal(await page.inputValue("#dialogBody input"),"Preserve this correction note");
    await page.fill("#dialogBody input","");
    await page.getByRole("button",{name:"应用到本次编辑"}).click();
    const pendingSave = await pauseResponse(page,"**/api/write");
    await page.fill("#comment","Saving before import");
    await page.click("#save");
    await pendingSave.pending;
    const blocked = await page.isDisabled("#importFile") && await page.isDisabled("#exportFile");
    await pendingSave.resume();
    assert.ok(blocked,"An active save must not leave a new import preview permanently disabled");
    await page.waitForSelector("#importFile:enabled");
    await open();
    await file.setInputFiles(extra);
    await page.waitForSelector("#commitImport:enabled");
    await dismiss();
    for (const lang of ["zh-CN","ja","en"]) {
        await page.selectOption("#uiLanguage",lang);
        for (const id of ["importFile","exportFile"]) {
            await page.click("#" + id);
            if (id === "exportFile") await page.waitForSelector("#jsonFile:enabled");
            else await page.locator("#dialogBody summary").click();
            for (const width of [1366,1211,1181,1101,1061,1024,900,861,768,681,520,390,320]) {
                await page.setViewportSize({width,height:715});
                const clipped = await page.evaluate(() => Array.from(document.querySelectorAll(
                    ".topbar,.project,.toolbar,.toolbar button,#modal,#dialogBody,#dialogActions,#dialogActions button"))
                    .filter(n=>n.scrollWidth>n.clientWidth+1).map(n=>[n.id||n.className,n.scrollWidth,n.clientWidth]));
                assert.deepEqual(clipped,[],lang+" "+id+" at "+width);
                if (width>860) assert.ok(await page.locator("#projectName").evaluate(node=>node.clientWidth>=45),
                    lang+" project name at "+width);
            }
            await dismiss();
            await page.setViewportSize({width:1440,height:900});
        }
    }
    console.log("JSON and XLSX previews, project confirmation, saved files, ZIP and namespace downloads, and responsive dialogs passed.");
}

async function definitions(page) {
    const run = (...args) => JSON.parse(execFileSync(cli,[...prefix,...args,"--project",emptyProject], {encoding:"utf8"}));
    const get = key => run("message", "get",key).operation.source;
    const select = key => page.waitForFunction(name => document.getElementById("detailKey").textContent === name, key);
    const modal = page.locator("#definitionDialog");
    const save = page.locator("#saveDefinition");
    const text = page.locator("#definitionText");
    let writes = 0;
    page.on("request", req => {
        if (req.method() === "POST" && req.url().endsWith("/api/source")) writes++;
    });
    await page.waitForSelector("#empty");
    assert.equal(await page.isChecked("#reviewEnabled"),false);
    for (const enabled of [true,false]) {
        await page.click("#reviewEnabled");
        await page.waitForSelector("#reviewEnabled:enabled");
        assert.equal(run("project", "review").operation.reviewEnabled,enabled);
        assert.equal(await page.isChecked("#reviewEnabled"),enabled);
    }
    assert.ok(await page.locator("#firstMessage").isVisible(), "Empty projects must offer message creation");
    await page.click("#firstMessage");
    await page.fill("#definitionKey","battle.lives");
    await text.fill("残り\n{");
    await page.fill("#definitionDesc","Retry hint");
    await page.click("#addArgument");
    await page.fill(".argument-name","n");
    await page.selectOption(".argument-type","int");
    await page.click(".add-example");
    await page.fill(".argument-example","9223372036854775807");
    assert.equal(writes,0);
    await save.click();
    await page.locator("#definitionError").filter({hasText:"E-SYNTAX"}).waitFor();
    await page.click("#definitionError");
    assert.equal(await text.evaluate(field => field.selectionStart),4, "Expected a literal after the opening brace");
    await text.fill("残り{$n :integer}回");
    const paused = await pauseResponse(page,"**/api/source");
    await save.click();
    await paused.pending;
    assert.ok(await save.isDisabled());
    await page.keyboard.press("Escape");
    assert.ok(await modal.isVisible());
    await paused.resume();
    await select("battle.lives");
    assert.equal(writes,2);
    const original = get("battle.lives");
    await page.fill("#text-current","My unsaved {$n :integer}");
    await page.fill("#comment","Check this new key");
    await page.selectOption("#uiLanguage","ja");
    await page.click("#editSource");
    await page.waitForSelector(".argument-example");
    assert.equal(await page.inputValue(".argument-example"),"9223372036854775807");
    assert.equal(await page.innerText("#definitionTitle"),"メッセージを編集");
    await page.fill("#definitionKey","game.remaining");
    await text.fill("あと{$n :integer}回");
    await page.fill(".argument-desc","Lives");
    await save.click();
    await select("game.remaining");
    assert.equal(await page.inputValue("#text-current"),"My unsaved {$n :integer}");
    assert.equal(await page.inputValue("#comment"),"Check this new key");
    assert.equal(get("game.remaining").message.id,original.message.id);
    assert.ok(fs.readFileSync(path.join(emptyProject,"messages/game.json"),"utf8").includes("9223372036854775807"));
    await page.selectOption("#uiLanguage","en");
    await page.click("#editSource");
    await page.waitForSelector(".argument-name");
    await text.fill("My change {$n :integer}");
    run("message", "move","game.remaining","game.lives");
    run("message", "set","game.lives","--text","External {$n :integer}");
    await save.click();
    await page.locator("#definitionConflict").filter({hasText:"External"}).waitFor();
    assert.equal(await text.inputValue(),"My change {$n :integer}");
    assert.equal(get("game.lives").message.text,"External {$n :integer}");
    await page.click("#keepDefinition");
    assert.equal(await page.inputValue("#definitionKey"),"game.lives","Keep should preserve a concurrent rename");
    assert.equal(await text.inputValue(),"My change {$n :integer}");
    await save.click();
    await modal.waitFor({state:"hidden"});
    assert.equal(get("game.lives").message.text,"My change {$n :integer}");
    assert.equal(await page.inputValue("#text-current"),"My unsaved {$n :integer}");
    await page.click("#newMessage");
    await page.fill("#definitionKey","menu.choose");
    await text.fill("{$mode}");
    await page.click("#addArgument");
    await page.fill(".argument-name","mode");
    await page.selectOption(".argument-type","enum");
    await page.click(".add-value");
    await page.fill(".argument-value","a,b");
    await page.setViewportSize({width:320,height:760});
    assert.ok(await modal.evaluate(el => [...el.querySelectorAll("fieldset,.definition-body"),el]
        .every(node => node.scrollWidth <= node.clientWidth + 1)), "Mobile source dialog must fit");
    await save.click();
    await modal.waitFor({state:"hidden"});
    assert.deepEqual(get("menu.choose").message.args.mode.values,["a,b"]);
    assert.equal(await page.inputValue("#text-current"),"My unsaved {$n :integer}");
    await page.setViewportSize({width:1280,height:850});
    // The source may be saved while another user edits the same translation.
    await page.click("#editSource");
    await page.waitForSelector(".argument-name");
    await page.fill("#definitionDesc","Changed hint");
    run("translation", "edit","game.lives","--locale","en","--by","other","--text","Outside {$n :integer}");
    await save.click();
    await page.locator("#dialogBody").filter({hasText:"Outside"}).waitFor();
    assert.equal(await page.inputValue("#text-current"),"My unsaved {$n :integer}");
    await page.click("#dismiss");
    const file = path.join(emptyProject,"messages/game.json");
    // Preserve int64 samples when simulating an external generated table.
    fs.writeFileSync(file,fs.readFileSync(file,"utf8").replace("{",'{ "generated": true,'));
    await page.click("#editSource");
    await page.waitForSelector("#generatedSource");
    assert.ok(await text.isDisabled());
    assert.ok(await save.isHidden());
    await page.click("#closeDefinition");
    console.log("Empty source, create, validation, int64, rename, draft, conflict, generated, mobile and three languages passed.");
}

async function followLink(page, address, id) {
    const url = new URL(address);
    url.searchParams.set("message", id);
    await page.goto(url.href);
    assert.equal(new URL(page.url()).hash, "");
    assert.equal(new URL(page.url()).search, "");
}

async function pauseResponse(page,pattern) {
    let resume;
    const release = new Promise(resolve => resume = resolve);
    const pending = page.waitForRequest(pattern);
    await page.route(pattern,async route => {
        const response = await route.fetch();
        await release;
        await route.fulfill({response});
    },{times:1});
    return {
        pending,
        async resume(waitForPaint = true) {
            const finished = page.waitForResponse(pattern);
            resume();
            await finished;
            if (waitForPaint) await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        }
    };
}

async function inlineNavigation(page) {
    const cell = page.locator(".data-row").filter({hasText:"menu.play"}).locator(".cell").last();
    const inline = page.getByRole("textbox",{name:"单元格译文"});
    await cell.dblclick();
    await inline.press("Alt+ArrowDown");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
    assert.equal(await inline.count(),0,"Changing messages must close the previous inline editor");
    await page.click("#prev");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "menu.play");
    const pending = await pauseResponse(page,"**/api/message/**");
    await page.click("#next");
    await pending.pending;
    await cell.dblclick();
    await inline.waitFor();
    await pending.resume();
    assert.equal(await page.innerText("#detailKey"),"menu.play","Opening inline editing supersedes earlier navigation");
    await inline.fill("Local edit");
    assert.equal(await page.inputValue("#text-current"),"Local edit");
    await inline.press("Escape");
    assert.equal(await page.inputValue("#text-current"),"Play");
    console.log("Inline editing follows the selected message across delayed keyboard navigation.");
}

async function delayedDialogs(page) {
    const original = read(menu);
    const review = read(menu);
    Object.values(review.entries)[0].current.issues = [{code:"accuracy",severity:"error",message:"Check Play"}];
    write(menu,review);
    await page.waitForSelector(".data-row.active .cell.bad");
    await page.click("#refresh");
    for (const dialog of ["remarks","context"]) {
        await page.waitForFunction(() => document.querySelector("#issueCount").textContent);
        const pending = await pauseResponse(page,"**/api/message/**");
        await page.click("#next");
        await pending.pending;
        await page.click("#" + dialog);
        await pending.resume();
        await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
        if (dialog === "remarks") {
            await page.fill("#dialogBody input","Only about Play");
            await page.click("#dialogActions .primary");
            assert.equal(await page.locator("#remarks.active").count(),0,"Notes must stay with the original message");
        } else {
            await page.getByRole("button",{name:"标记已解决"}).click();
            assert.equal(await page.locator("#modal[open]").count(),0,"A stale issue must not trigger a write");
        }
        assert.equal(await page.getAttribute("#toast","data-i18n"),"reviewChanged");
        await page.click("#prev");
    }
    await page.waitForFunction(() => document.querySelector("#issueCount").textContent);
    write(menu,original);
    await page.waitForSelector(".data-row.active .cell.bad",{state:"detached"});
    await page.click("#refresh");
    await page.waitForFunction(() => !document.querySelector("#issueCount").textContent);
    console.log("Delayed navigation cannot apply review notes or resolve an issue on another message.");
}

async function delayedReview(page) {
    const field = page.locator("#text-current");
    await page.check("#alsoReview");
    const pending = await pauseResponse(page,"**/api/message/**");
    await field.press("Alt+ArrowDown");
    await pending.pending;
    await field.press("Control+Shift+Enter");
    await pending.resume();
    assert.equal(await page.locator("#modal[open]").count(),0);
    await page.waitForSelector("#detailState .approved");
    assert.equal(await page.innerText("#detailKey"),"menu.play");
    assert.equal(current().state,"approved");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    const shop = read(path.join(project,"translations/en/shop.json"));
    assert.ok(Object.values(shop.entries).every(e => e.current.state === "draft"));
    await page.fill("#query","shop.");
    await page.waitForFunction(() => document.querySelector("#total").textContent === "2" && !!document.querySelector("#text-current"));
    await page.check("#alsoReview");
    const write = await pauseResponse(page,"**/api/write");
    assert.equal(await page.isEnabled("#insert"),true);
    await field.press("Control+Shift+Enter");
    await write.pending;
    assert.equal(await page.isDisabled("#insert"),true,"Insert must follow the write lock");
    assert.ok(await page.isDisabled("#newMessage"),"Creation must wait for a pending review");
    await write.resume();
    await page.waitForSelector("#detailState .approved");
    assert.ok(await page.isEnabled("#newMessage"),"Creation must resume after review without a reload");
    assert.equal(await page.innerText("#detailKey"),"shop.buy_confirm","Approval must stay on the same message");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    assert.equal(await page.isEnabled("#insert"),true);
    const filters = await pauseResponse(page,"**/api/page?**");
    await page.fill("#query","menu");
    await page.locator("#filters button").filter({hasText:"全部消息"}).click();
    await filters.pending;
    assert.equal(await page.inputValue("#query"),"menu");
    assert.equal(await page.locator("#sheet input[type=checkbox]:enabled").count(),0);
    assert.equal(await page.isEnabled("#importFile"),false);
    assert.equal(await page.isEnabled("#exportFile"),false);
    await filters.resume();
    await page.waitForFunction(() => document.querySelector("#total").textContent === "1");
    await page.click("#clearQuery");
    await page.waitForFunction(() => document.querySelector("#total").textContent === "5" &&
        document.querySelector("#previewText").textContent === "Play");
    const refresh = await pauseResponse(page,"**/api/page?**");
    await page.click("#refresh");
    await refresh.pending;
    await field.fill("Still editing");
    await refresh.resume();
    await page.waitForFunction(() => document.querySelector("#previewText").textContent === "Still editing");
    assert.equal(await field.inputValue(),"Still editing");
    await field.fill("Play");
    console.log("Pending navigation, stable approval, filtered selection and refresh races passed.");
}

async function editorLinks(page, address) {
    const entries = read(path.join(project,"translations/en/test.json")).entries;
    const linked = Object.keys(entries).find(key => entries[key].key === "test.multi_select");
    await followLink(page,address,linked.toUpperCase());
    await page.waitForSelector("#text-current");
    assert.equal(await page.innerText("#detailKey"), "test.multi_select");
    assert.equal(await page.innerText("#total"), "5");
    assert.equal(await page.isEnabled("#prev"), true);
    await page.click("#prev");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "test.literal");
    await followLink(page,address,"99999999-9999-4999-8999-999999999999");
    await page.waitForSelector("#messageBar button");
    assert.equal(await page.locator("#text-current").count(), 0);
    assert.equal(await page.isDisabled("#importFile"),true);
    assert.equal(await page.isDisabled("#exportFile"),true);
    assert.equal(await page.isDisabled("#ai"),true);
    await page.click("#messageBar button");
    await page.waitForSelector("#text-current");
    assert.equal(await page.innerText("#detailKey"), "menu.play");
    console.log("Editor links select the UUID, retain adjacent messages and reject stale links.");
}

async function searchAndExport(page) {
    const count = n => page.waitForFunction(value => document.querySelector("#total").textContent === value, String(n));
    await page.selectOption("#searchField","source");
    await page.fill("#query","Play");
    await count(0);
    assert.equal(await page.locator("#empty").isVisible(),true);
    await page.selectOption("#searchField","translation");
    await count(1);
    await page.waitForSelector("#text-current");
    assert.equal(await page.innerText("#rows .cell mark"),"Play");
    await page.locator("#groups button").filter({hasText:"shop"}).click();
    await count(0);
    await page.click("#resetFilters");
    await count(5);
    assert.equal(await page.inputValue("#query"),"");
    assert.equal(await page.inputValue("#searchField"),"all");
    await page.selectOption("#searchField","key");
    await page.fill("#query","shop.");
    await count(2);
    assert.equal(await page.locator("#rows .key mark").count(),2);
    await page.click("#clearQuery");
    await count(5);
    await page.click("#resetFilters");
    await page.waitForSelector("#text-current");
    await page.selectOption("#searchField","translation");
    await page.fill("#query","Buy");
    await count(1);
    const match = page.locator("#rows .cell mark");
    assert.equal(await match.innerText(),"Buy");
    assert.ok(await match.evaluate(node =>
        node.getBoundingClientRect().right < node.parentElement.getBoundingClientRect().right));
    await page.fill("#query","$count");
    await count(2);
    assert.equal(await match.first().innerText(),"$count");
    await page.waitForSelector("#text-current");
    const buffer = await page.inputValue("#text-current");
    await page.fill("#text-current",buffer + " ");
    page.once("dialog", dialog => dialog.dismiss());
    await page.click("#resetFilters");
    assert.equal(await page.inputValue("#text-current"),buffer + " ");
    assert.equal(await page.inputValue("#query"),"$count");
    assert.equal(await page.inputValue("#searchField"),"translation");
    await page.fill("#text-current",buffer);
    await page.click("#resetFilters");
    await count(5);
    await page.waitForSelector("#text-current");
    for (const key of ["menu.play","test.literal"]) {
        await page.locator(".data-row").filter({hasText:key}).locator("input").check();
    }
    await page.click("#exportFile");
    assert.match(await page.locator("#workbookScope option:checked").innerText(),/2/);
    await page.click("#exportJson");
    await page.waitForSelector("#jsonFile:enabled");
    assert.ok(await page.isDisabled("#downloadExport"),"Changing formats must not widen a selection without an explicit choice");
    await page.click("#exportXlsx");
    assert.equal(await page.inputValue("#workbookScope"),"@selected");
    const exported = page.waitForRequest(request => request.method() === "POST" && request.url().includes("/api/export?"));
    const download = page.waitForEvent("download");
    await page.click("#downloadExport");
    const selected = (await exported).postDataJSON();
    assert.equal(selected.length,2);
    const filename = path.join(work,"selected.xlsx");
    await (await download).saveAs(filename);
    if (process.env.LOCC_XLSX_PYTHON) {
        execFileSync(process.env.LOCC_XLSX_PYTHON, ["-c", [
            "import openpyxl,sys",
            "sheet=openpyxl.load_workbook(sys.argv[1])['Translations']",
            "assert [c.value for c in sheet['A'][1:]]==['menu.play','test.literal']"
        ].join("\n"), filename]);
    }
    await page.click("#dismiss");
    await page.click("#selectedCount button");
    assert.equal(received,0);
    console.log("Field search, reset, literal match highlights and selected-only XLSX export passed.");
}

async function focusedReview(page) {
    const field = page.locator("#text-current");
    const picker = page.locator("#uiLanguage");
    const focus = page.locator("#focusReview");
    const key = page.locator("#detailKey");
    await page.waitForFunction(() => document.querySelector("#previewText").textContent === "Play");
    assert.ok(await focus.isVisible());
    await field.focus();
    for (const mode of [{isComposing:true},{repeat:true}]) {
        await field.dispatchEvent("keydown",{key:"Enter",ctrlKey:true,shiftKey:true,bubbles:true,...mode});
        assert.equal(await page.locator("#modal[open]").count(),0);
    }
    assert.equal(current().state,"draft");
    await page.evaluate(() => {
        Object.defineProperty(navigator, "clipboard", {value:{writeText:async text => { window.copiedText = text; }}});
    });
    await page.click("#copyKey");
    assert.equal(await page.evaluate(() => window.copiedText), "menu.play");
    await page.click("#copy");
    assert.equal(await page.evaluate(() => window.copiedText), Object.keys(read(menu).entries)[0]);
    const height = (await field.boundingBox()).height;
    const grip = page.getByRole("separator");
    assert.equal(await grip.isVisible(),true);
    const bounds = await grip.boundingBox();
    const x = bounds.x + bounds.width / 2;
    const y = bounds.y + bounds.height / 2;
    await page.mouse.move(x,y);
    await page.mouse.down();
    await page.mouse.move(x,y-64,{steps:5});
    await page.mouse.up();
    assert.ok((await field.boundingBox()).height >= height+60);
    await grip.press("ArrowUp");
    assert.ok((await field.boundingBox()).height >= height+80);
    await grip.dblclick();
    assert.equal((await field.boundingBox()).height,height);
    await focus.click();
    assert.equal(await focus.getAttribute("aria-pressed"),"true");
    assert.equal(await grip.isVisible(),false);
    assert.ok((await field.boundingBox()).height > height * 1.5);
    await field.fill("Unsaved draft");
    await page.fill("#comment","Unsaved comment");
    await field.dispatchEvent("keydown",{key:"Enter",ctrlKey:true,shiftKey:true,isComposing:true,bubbles:true});
    assert.equal(await page.locator("#modal[open]").count(),0);
    assert.equal(current().text,"Play");
    await picker.selectOption("ja");
    assert.equal(await field.inputValue(),"Unsaved draft");
    assert.equal(await focus.getAttribute("aria-pressed"),"true");
    await page.keyboard.press("Escape");
    assert.equal(await focus.getAttribute("aria-pressed"),"false");
    assert.equal(await field.inputValue(),"Unsaved draft");
    page.once("dialog", dialog => dialog.dismiss());
    await page.click("#revert");
    assert.equal(await field.inputValue(),"Unsaved draft");
    page.once("dialog", dialog => dialog.accept());
    await page.click("#revert");
    assert.equal(await field.inputValue(),"Play");
    assert.equal(await page.isVisible("#revert"),false);
    assert.equal(await page.inputValue("#comment"),"");
    await picker.selectOption("en");
    await page.click("#shortcuts");
    assert.equal(await page.innerText("#dialogTitle"),"Keyboard shortcuts");
    await page.keyboard.press("Alt+ArrowDown");
    assert.equal(await key.innerText(),"menu.play");
    await page.keyboard.press("Escape");
    await page.keyboard.press("Alt+ArrowDown");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "shop.buy_confirm");
    await page.keyboard.press("Alt+ArrowUp");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "menu.play");
    await focus.click();
    await page.keyboard.press("Control+k");
    assert.ok(await page.locator("#query").evaluate(node => node === document.activeElement));
    assert.equal(await focus.getAttribute("aria-pressed"),"false");
    await page.keyboard.press("Control+/");
    await page.waitForSelector("#modal[open]");
    await page.keyboard.press("Escape");
    await picker.selectOption("zh-CN");

    const original = read(menu);
    write(menu,{...original, entries:{}});
    await page.locator("#rows .data-row").filter({hasText:"未翻译"}).waitFor();
    await page.click("#refresh");
    await page.waitForSelector("#useSource");
    assert.equal(await field.inputValue(),"");
    await page.click("#useSource");
    assert.equal(await field.inputValue(),"開始");
    assert.equal(await page.isEnabled("#save"),true);
    assert.equal(await page.isVisible("#useSource"),false);
    assert.deepEqual(read(menu).entries,{});
    page.once("dialog", dialog => dialog.accept());
    await page.click("#revert");
    assert.equal(await field.inputValue(),"");
    write(menu,original);
    await page.locator("#rows .data-row").filter({hasText:"Play"}).waitFor();
    await page.click("#refresh");
    await page.waitForFunction(() => document.querySelector("#previewText").textContent === "Play");
    assert.equal(received,0);
    console.log("Focus layout, keyboard and modal guards, copy, restore and use-source actions passed.");
}

async function initialLanguages(browser, url) {
    for (const [locale, expected] of [["ja-JP", "ja"], ["en-GB", "en"], ["fr-FR", "zh-CN"]]) {
        const fresh = await browser.newPage({locale});
        await fresh.goto(url);
        await fresh.waitForSelector("#text-current");
        assert.equal(await fresh.inputValue("#uiLanguage"), expected);
        await fresh.close();
    }
    const unsigned = await browser.newPage({locale:"ja-JP"});
    await unsigned.goto(new URL(url).origin);
    await unsigned.waitForSelector("#messageBar");
    assert.match(await unsigned.innerText("#messageBar"), /セッション/);
    await unsigned.selectOption("#uiLanguage","en");
    assert.match(await unsigned.innerText("#messageBar"), /Session expired/);
    const refreshes = [];
    unsigned.on("request",request => {
        if (request.url().endsWith("/api/ai/source-checks")) refreshes.push(request.url());
    });
    await unsigned.route("**/api/page?**", route => route.fulfill({status:503}));
    await unsigned.click("#refresh");
    await unsigned.locator("#messageBar").filter({hasText:"HTTP 503"}).waitFor();
    await unsigned.selectOption("#uiLanguage","zh-CN");
    assert.equal(await unsigned.innerText("#messageBar"), "请求失败（HTTP 503）");
    assert.equal(refreshes.length,0,"A failed page refresh must retain its own error without polling the badge");
    await unsigned.close();
}

async function interfaceLanguages(page) {
    const picker = page.locator("#uiLanguage");
    const field = page.locator("#text-current");
    await page.waitForFunction(() => document.querySelector("#previewText").textContent === "Play");
    assert.deepEqual(await picker.locator("option").allTextContents(), ["简体中文", "日本語", "English"]);
    assert.equal(await picker.inputValue(), "zh-CN");
    const shop = path.join(project, "translations/en/shop.json");
    const original = fs.readFileSync(shop);
    const draft = "草稿 · 下書き · Draft";
    await page.fill("#query", "buy_confirm");
    await page.waitForFunction(() => document.querySelector("#total").textContent === "1");
    await page.getByRole("combobox", {name:"count"}).fill("2");
    await page.waitForFunction(() => document.querySelector("#previewText").textContent === "[confirm] Buy 2 items");
    await page.locator("#rows input[type=checkbox]").check();
    const pattern = await field.inputValue();
    const edited = pattern.replaceAll("Buy", draft);
    await field.fill(edited);
    await page.waitForFunction(text => document.querySelector("#previewText").textContent.includes(text),draft);
    const selected = await page.locator("#detailKey").textContent();
    const source = await page.locator("#sourceText").textContent();
    const result = await page.locator("#previewText").textContent();
    for (const [locale, title, save, target, state] of [
        ["ja", "すべてのメッセージ", "保存", "翻訳先の言語", "翻訳待ち"],
        ["en", "All messages", "Save", "Target language", "Pending"],
        ["zh-CN", "全部消息", "保存", "目标语言", "待翻译"]
    ]) {
        await picker.selectOption(locale);
        assert.equal(await page.locator("html").getAttribute("lang"),locale);
        assert.equal(await page.locator("#sectionTitle").textContent(),title);
        assert.equal(await page.locator("#save").innerText(),save);
        assert.equal(await page.innerText("#autosaveOption"),{
            "zh-CN":"每 10 秒自动保存",ja:"10 秒ごとに自動保存",en:"Auto-save every 10 seconds"
        }[locale]);
        assert.equal(await page.locator("#locale").getAttribute("aria-label"),target);
        assert.equal(await page.locator("#locale").inputValue(),"en");
        assert.equal(await page.locator("#rows .badge").innerText(),state);
        assert.equal(await page.locator("#query").inputValue(),"buy_confirm");
        assert.equal(await page.locator("#rows input[type=checkbox]").isChecked(),true);
        assert.equal(await page.locator("#detailKey").textContent(),selected);
        assert.equal(await page.locator("#sourceText").textContent(),source);
        assert.equal(await page.locator("#sourceText").getAttribute("lang"),"ja");
        assert.equal(await field.inputValue(),edited);
        assert.equal(await field.getAttribute("lang"),"en");
        assert.equal(await page.locator("#previewText").textContent(),result);
        assert.equal(await page.locator("#previewText").getAttribute("lang"),"en");
        assert.equal(await page.getByRole("combobox",{name:"count"}).inputValue(),"2");
        assert.ok(await page.locator("#save").isEnabled());
        assert.equal(await page.locator("#save svg").count(),1);
        await page.click("#context");
        const context = await page.innerText("#dialogBody");
        assert.ok(context.includes("shop.purchase_success"));
        assert.doesNotMatch(context,/\$count · int/);
        await page.click("#dismiss");
    }
    await field.fill(pattern);
    await picker.selectOption("ja");
    await page.reload();
    await page.waitForSelector("#rows .data-row");
    assert.equal(await picker.inputValue(),"ja");
    assert.equal(await page.locator("#sectionTitle").textContent(),"すべてのメッセージ");
    await localizedControls(page);
    await picker.selectOption("zh-CN");
    assert.deepEqual(fs.readFileSync(shop), original);
    assert.equal(received, 0);
    console.log("Three Studio languages, dialogs, in-place unsaved editing and reload persistence passed.");
}

async function localizedControls(page) {
    const picker = page.locator("#uiLanguage");
    for (const [lang, titles] of [
        ["ja",["文脈","修正メモ","レビュー統計","インポート","エクスポート","AI ジョブ"]],
        ["en",["Context","Review notes","Review statistics","Import","Export","AI jobs"]]
    ]) {
        await picker.selectOption(lang);
        for (const [index, id] of ["context","remarks","calibration","importFile","exportFile","ai"].entries()) {
            await page.click("#" + id);
            await page.waitForSelector("#modal[open]");
            assert.equal(await page.locator("#dialogTitle").innerText(), titles[index]);
            if (id === "context") assert.doesNotMatch(await page.innerText("#dialogBody"),/human:sample/);
            if (id === "importFile") {
                assert.ok((await page.innerText("#dialogBody")).includes(lang === "ja" ? "ファイルを選択" : "Choose file"));
                const selection = page.waitForEvent("filechooser");
                await page.click("#upload");
                await (await selection).setFiles({name:"原文.json", mimeType:"application/json", buffer:Buffer.from("{}")});
                assert.ok((await page.innerText("#dialogBody")).includes("原文.json"));
            }
            await page.click("#dismiss");
        }
        for (const width of [900,768,390,320]) {
            await page.setViewportSize({width,height:800});
            if (width <= 860) await page.click("#toggleMenu");
            assert.ok(await picker.isVisible());
            assert.ok(await page.locator("main").evaluate(main => main.clientWidth >= innerWidth * 0.7));
            assert.ok(await page.locator("#sectionTitle").evaluate(node => node.scrollWidth <= node.clientWidth + 1),
                lang + " title at " + width);
            assert.ok(await page.locator("#filters button").evaluateAll(nodes =>
                nodes.every(node => node.scrollWidth <= node.clientWidth + 1)));
            assert.ok(await page.locator("#head > div").evaluateAll(nodes =>
                nodes.every(node => node.scrollWidth <= node.clientWidth + 1)));
            assert.ok(await page.locator(".toolbar button:visible").evaluateAll(nodes =>
                nodes.every(node => node.scrollWidth <= node.clientWidth + 1)), lang + " toolbar at " + width);
            if (width === 320) {
                assert.equal(await page.locator("#head .lang").isVisible(),false);
                assert.equal(await page.locator("#query").getAttribute("placeholder"), lang === "ja" ? "検索" : "Search");
            }
            if (width <= 860) await page.click("#toggleMenu");
        }
        await page.setViewportSize({width:1440,height:900});
    }
}

async function workflow(page) {
    const text = (id, value) => page.waitForFunction(([selector, content]) =>
        document.querySelector(selector)?.textContent === content, [id, value]);
    const click = name => page.getByRole("button", { name, exact: true }).click();
    const row = key => page.locator(".data-row").filter({ hasText: key });
    const field = page.locator("#text-current");
    const body = page.locator("#dialogBody");
    const defects = [];
    await text("#previewText", "Play");
    await page.fill("#query", "buy_confirm");
    await text("#total", "1");
    await text("#previewText", "[confirm] Buy 1 item");
    await page.getByRole("combobox", { name: "count" }).fill("2");
    await text("#previewText", "[confirm] Buy 2 items");
    await page.fill("#query", "");
    await text("#total", "5");
    await row("shop.purchase_success").click();
    await page.locator('[aria-label="itemName"]').fill("<b>untrusted</b>");
    await text("#previewText", "You obtained <b>untrusted</b>!");
    assert.equal(await page.locator("#previewText b").count(), 0);
    await row("menu.play").click();
    await text("#previewText", "Play");
    await field.fill("Line\n{");
    await page.locator("#patternError").filter({hasText: "E-SYNTAX"}).waitFor();
    await page.click("#patternError");
    assert.equal(await field.evaluate(node => node.selectionStart), 6);
    await field.fill("Play");
    await row("menu.play").locator(".cell").last().dblclick();
    const inline = page.getByRole("textbox", { name: "单元格译文" });
    await inline.fill("Play now");
    await inline.dispatchEvent("keydown",{key:"Enter",isComposing:true,bubbles:true});
    assert.ok(await inline.isVisible(),"IME confirmation must not save inline edits");
    await inline.press("Enter");
    await text("#previewText", "Play now");
    await page.waitForFunction(() => document.querySelector("#editState").textContent === "已暂存");
    assert.equal(current().text, "Play now");
    console.log("Search, live MF2, escaped parameter text, syntax location and inline editing passed.");

    const disk = read(menu);
    Object.values(disk.entries)[0].current.text = "Not reviewed";
    write(menu, disk);
    await row("menu.play").filter({hasText:"Not reviewed"}).waitFor();
    await page.waitForTimeout(150);
    if (await field.inputValue() !== "Play now") {
        defects.push("The disk watcher silently replaced the reviewer's selection.");
    } else {
        await click("完成翻译");
        await text("#dialogTitle", "保存冲突");
        assert.equal(current().state, "draft");
        await click("放弃本地修改并重载");
        await text("#previewText","Not reviewed");
    }
    let resumeRefresh, refreshStarted;
    const ready = new Promise(resolve => refreshStarted = resolve);
    const paused = new Promise(resolve => resumeRefresh = resolve);
    await page.route("**/api/page?**", async route => {
        const snapshot = await route.fetch();
        refreshStarted();
        await paused;
        await route.fulfill({response:snapshot});
    }, {times: 1});
    const external = read(menu);
    Object.values(external.entries)[0].current.text = "Outside edit";
    write(menu, external);
    await ready;
    await field.fill("Local buffer");
    resumeRefresh();
    await page.locator("#messageBar").filter({hasText: "磁盘文件已更新"}).waitFor();
    await page.selectOption("#uiLanguage","en");
    assert.match(await page.innerText("#messageBar"), /Files changed on disk/);
    assert.equal(await page.innerText("#messageBar button"),"Reload");
    assert.equal(await field.inputValue(), "Local buffer");
    await click("Save");
    await page.waitForSelector("#modal[open]");
    await text("#dialogTitle", "Save conflict");
    assert.match(await body.textContent(), /Local buffer/);
    assert.match(await body.textContent(), /Outside edit/);
    await click("Keep editing");
    await page.selectOption("#uiLanguage","zh-CN");
    assert.equal(await page.innerText("#messageBar button"),"查看差异");
    assert.equal(await field.inputValue(), "Local buffer");
    assert.equal(current().text, "Outside edit");
    await click("保存");
    await click("放弃本地修改并重载");
    await text("#previewText", "Outside edit");
    console.log("External edit retained both buffers and prevented lost updates.");

    const confirmation = page.locator("#jobConfirmation[open]");
    const customPlan = "**/api/ai/plan?provider=custom-api";
    for (const [range,key] of [["current","menu.play"],["selected","shop.buy_confirm"]]) {
        const item = row(key);
        const id = await item.getAttribute("data-id");
        if (range === "selected") await item.locator("input[type=checkbox]").check();
        await page.click("#ai");
        await page.waitForSelector("#aiProvider");
        assert.equal(await page.inputValue("#aiProvider"),"custom-api");
        assert.equal(await page.inputValue("#aiScope"),range);
        const plan = page.waitForResponse(customPlan);
        await click("启动");
        const payload = (await plan).request().postDataJSON();
        assert.deepEqual(payload.ids,[id]);
        assert.equal(payload.keys,undefined);
        await confirmation.getByText(key,{exact:true}).waitFor();
        await click("取消");
        await click("关闭");
        if (range === "selected") await item.locator("input[type=checkbox]").uncheck();
    }
    await page.click("#ai");
    await page.waitForSelector("#aiProvider");
    for (const change of [
        () => page.selectOption("#aiScope","all"),
        () => page.selectOption("#aiTask","review"),
        async () => {
            await page.selectOption("#aiProvider","anthropic");
            await page.selectOption("#aiProvider","custom-api");
        },
        () => click("关闭")
    ]) {
        const pending = await pauseResponse(page,customPlan);
        await click("启动");
        await pending.pending;
        assert.ok(await page.isDisabled("#startJob"));
        await change();
        await pending.resume();
        assert.ok(!await confirmation.isVisible(),"A superseded count must not open the confirmation");
    }
    assert.equal(received,0,"Counting messages or cancelling must not send any model request");
    async function start() {
        await page.click("#ai");
        await text("#dialogTitle", "AI 作业");
        await page.waitForSelector("#aiProvider");
        await click("启动");
        await confirmation.getByText("将处理 1 条消息").waitFor();
        await click("确认");
    }
    await start();
    const until = Date.now() + 5000;
    while (received < 1 && Date.now() < until) await page.waitForTimeout(40);
    assert.equal(received, 1);
    await page.locator("#runLog").filter({hasText:"menu.play"}).waitFor();
    assert.match(await page.innerText("#runSummary"),/请求模型.*menu\.play/);
    assert.equal(await page.locator("#runProgress").getAttribute("value"),"0");
    assert.equal(await page.locator("#runProgress").getAttribute("max"),"1");
    await click("后台运行");
    await page.waitForSelector('#aiLogButton[data-state="running"]');
    assert.match(await page.innerText("#aiLogButton"),/0\s*\/\s*1/);
    await page.click("#aiLogButton");
    await page.locator("#runLog").filter({hasText:"menu.play"}).waitFor();
    assert.equal(received,1,"Reopening progress must not submit another job");
    await click("取消作业");
    await body.locator("#runState").getByText("已取消",{exact:true}).waitFor();
    await click("关闭");
    assert.equal(current().text, "Outside edit");
    hold = false;
    await start();
    await body.locator("#runState").getByText("处理完成",{exact:true}).waitFor();
    assert.match(await body.textContent(), /请求 1 次/);
    await click("关闭");
    await page.waitForSelector("#proposalHint:visible");
    assert.equal(await page.locator("#text-candidate").count(),0);
    assert.equal(await field.inputValue(), "Outside edit");
    await page.selectOption("#uiLanguage","en");
    for (const width of [900,390,320]) {
        await page.setViewportSize({width,height:720});
        const positions = await page.locator("#clearTranslation,#save,#complete").evaluateAll(nodes =>
            nodes.map(node => Math.round(node.getBoundingClientRect().top)));
        assert.equal(new Set(positions).size,1,"Keep translation actions together at " + width);
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    }
    await page.setViewportSize({width:1440,height:900});
    await page.selectOption("#uiLanguage","zh-CN");
    await page.selectOption("#uiLanguage","ja");
    await page.click("#proposalHint");
    assert.equal(await page.innerText("#proposalText"),"Enter game");
    assert.equal(await page.innerText("#accept"),"候補を採用");
    await page.click("#dismiss");
    await page.selectOption("#uiLanguage","en");
    await field.fill("Unsaved text");
    await page.click("#proposalHint");
    assert.equal(await page.innerText("#accept"),"Accept candidate");
    assert.equal(await page.isDisabled("#accept"),true);
    assert.equal(await page.isDisabled("#reject"),true);
    await page.click("#dismiss");
    await page.selectOption("#uiLanguage","zh-CN");
    await field.fill("Outside edit");
    await page.click("#proposalHint");
    await click("采纳候选");
    await text("#previewText", "Enter game");
    assert.equal(current().state, "draft");
    await page.check("#alsoReview");
    await field.press("Control+Shift+Enter");
    await page.waitForSelector("#detailState .approved");
    await text("#detailKey", "menu.play");
    assert.equal(current().state, "approved");
    await page.click("#calibration");
    await body.getByText("custom-api/writer", {exact: true}).waitFor();
    assert.equal(await body.locator("td").nth(4).textContent(), "1");
    assert.equal(await page.innerText('[data-total="unchanged"] strong'),"1");
    await click("关闭");
    console.log("AI cancellation, candidate review, human approval and calibration passed.");

    await page.click("#exportFile");
    await page.click("#exportXlsx");
    const download = page.waitForEvent("download");
    await page.click("#downloadExport");
    const workbook = path.join(work,"review.xlsx");
    await (await download).saveAs(workbook);
    await click("关闭");
    assert.equal(current().state,"approved");
    if (process.env.LOCC_XLSX_PYTHON) {
        execFileSync(process.env.LOCC_XLSX_PYTHON,["-c",[
            "import openpyxl,sys",
            "book=openpyxl.load_workbook(sys.argv[1])",
            "sheet=book['Translations']",
            "assert sheet.max_row==6 and sheet['A2'].value=='menu.play' and sheet['C2'].value=='Enter game'",
            "assert sheet.column_dimensions['L'].hidden and sheet['L1'].value=='locc.v1'",
            "sheet['C2']='Workbook edit'",
            "sheet['C3']='{'",
            "book.save(sys.argv[1])"
        ].join("\n"),workbook]);
        await page.click("#importFile");
        await page.setInputFiles("#upload",workbook);
        const summary = page.locator("#importReport");
        await summary.getByText(/可导入 1/).waitFor();
        assert.match(await summary.innerText(),/候选/);
        assert.match(await summary.innerText(),/Row 3/);
        assert.match(await summary.innerText(),/shop.buy_confirm/);
        assert.equal(current().text,"Enter game");
        assert.equal(Object.values(read(menu).entries)[0].candidate,undefined);
        await click("导入有效行");
        await summary.getByText(/已导入 1/).waitFor();
        assert.ok(await page.isDisabled("#commitImport"));
        await click("关闭");
        await page.waitForSelector("#proposalHint:visible");
        await page.click("#proposalHint");
        assert.equal(await page.innerText("#proposalText"),"Workbook edit");
        assert.equal(current().state,"approved");
        await click("拒绝候选");
        await page.waitForSelector("#proposalHint",{state:"hidden"});
        console.log("Edited locc XLSX imported only valid rows, preserved approved text and exposed a reviewable candidate.");
    }
    await page.click("#importFile");
    const replacement = read(menu);
    Object.values(replacement.entries)[0].current.text = "External edit";
    await page.setInputFiles("#upload",{name:"menu.json",mimeType:"application/json",
        buffer:Buffer.from(JSON.stringify(replacement))});
    await page.locator("#importReport").getByText(/E-CONFLICT/).waitFor();
    assert.ok(await page.isDisabled("#commitImport"));
    await click("关闭");
    assert.equal(current().text,"Enter game");
    assert.equal(current().state,"approved");
    console.log("Saved workbook export and JSON conflict protection for approved text passed.");
    for (const key of ["shop.buy_confirm","shop.purchase_success","test.literal","test.multi_select"]) {
        await row(key).click();
        await text("#detailKey",key);
        await click("完成翻译");
        await page.waitForSelector("#detailState .translated");
        await click("完成校对");
        await page.waitForFunction(k => {
            const rows = [...document.querySelectorAll(".data-row")];
            return rows.some(row => row.querySelector(".key").textContent === k && row.querySelector(".badge.approved"));
        }, key);
    }
    await text("#percent","100%");
    const result = execFileSync(cli,[...prefix,"build","--profile","release","--project",project,"--out",path.join(work,"out")]);
    assert.equal(JSON.parse(result).success, true);
    console.log("All five messages approved through Studio and the offline release built.");
    await page.setViewportSize({ width: 390, height: 845 });
    await row("menu.play").click();
    await text("#previewText", "Enter game");
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    assert.deepEqual(defects, []);
    console.log("Stale approvals and preview confirmation races passed.");
}

async function largeList(page, address) {
    await page.waitForFunction(() => document.querySelector("#total").textContent.replace(/,/g, "") === "60000");
    await page.waitForSelector("#detailState .approved");
    const first = await page.innerText("#detailKey");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    await page.locator("#viewport").evaluate(node => node.scrollTop = node.scrollHeight);
    await page.getByText("region059.entry_59999", {exact:true}).first().waitFor();
    const oldWindow = await pauseResponse(page,"**/api/page?**");
    await page.locator("#viewport").evaluate(node => node.scrollTop = 0);
    await oldWindow.pending;
    await page.locator("#viewport").evaluate(node => node.scrollTop = node.scrollHeight);
    await page.waitForFunction(() => document.querySelector("#range").textContent.startsWith("59,"));
    await oldWindow.resume();
    assert.equal(await page.getByText("region059.entry_59999",{exact:true}).count(),1,"An old window displaced visible rows");
    const saved = await page.inputValue("#text-current");
    await page.click("#focusReview");
    const delay = await pauseResponse(page,"**/api/page?**");
    await page.keyboard.press("Alt+ArrowDown");
    await delay.pending;
    await page.fill("#text-current","Temporary edit");
    await delay.resume();
    assert.equal(await page.innerText("#detailKey"),first);
    assert.equal(await page.inputValue("#text-current"),"Temporary edit");
    await page.fill("#text-current",saved);
    await page.keyboard.press("Escape");
    await page.locator("#viewport").evaluate(node => node.scrollTop = node.scrollHeight);
    await page.getByText("region059.entry_59999", {exact: true}).first().click();
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region059.entry_59999");
    const last = await page.locator(".data-row.active").getAttribute("data-id");
    await followLink(page,address,last);
    await page.waitForSelector("#text-current");
    assert.equal(await page.innerText("#detailKey"),"region059.entry_59999");
    const position = await page.locator("#viewport").evaluate(view => view.scrollTop);
    await page.selectOption("#uiLanguage","ja");
    assert.equal(await page.locator("#viewport").evaluate(view => view.scrollTop), position);
    assert.equal(await page.innerText("#detailKey"),"region059.entry_59999");
    assert.match(await page.innerText("#range"), /60,000 件中/);
    await page.selectOption("#uiLanguage","zh-CN");
    await page.click("#filters [data-status=approved]");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region000.entry_00001");
    await page.locator("#viewport").evaluate(node => node.scrollTop = node.scrollHeight);
    await page.getByText("region059.entry_59999",{exact:true}).first().click();
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region059.entry_59999");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    assert.equal(await page.innerText("#rows .active .key"),"region059.entry_59999");
    await page.click("#complete");
    await page.waitForSelector("#detailState .translated");
    assert.equal(await page.innerText("#rows .active .key"),"region059.entry_59999");
    await page.click("#approve");
    await page.waitForSelector("#detailState .approved");
    assert.equal(await page.innerText("#rows .active .key"),"region059.entry_59999");
    await followLink(page,address,last);
    await page.waitForSelector("#detailState .approved");
    await page.click("#focusReview");
    await page.keyboard.press("Alt+ArrowUp");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region059.entry_59998");
    await page.keyboard.press("Escape");
    await page.locator("#rows .data-row.active").filter({hasText:"region059.entry_59998"}).waitFor();
    assert.ok(await page.locator("#rows .data-row").count() <= 100);
    await page.fill("#query", "region042.entry_42019");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region042.entry_42019");
    assert.equal(await page.locator("#rows .data-row").count(), 1);
    await page.fill("#query", "region042.entry_42000");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region042.entry_42000");
    await page.click("#reopen");
    await page.waitForSelector("#detailState .pending");
    await page.fill("#text-current", "Expedition at scale");
    await page.keyboard.press("Control+s");
    await page.locator("#rows .data-row").filter({hasText:"Expedition at scale"}).waitFor({timeout:30000});
    await page.waitForFunction(() => document.querySelector("#editState").textContent === "已暂存");
    await page.click("#clearQuery");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region000.entry_00000");
    const refresh = await pauseResponse(page,/\/api\/page\?.*offset=0&/);
    await page.fill("#text-current","Expedition while scrolling");
    await page.keyboard.press("Control+s");
    await refresh.pending;
    await page.locator("#viewport").evaluate(view => view.scrollTop = view.scrollHeight);
    await page.waitForFunction(() => document.querySelector("#range").textContent.startsWith("59,"));
    await refresh.resume();
    await page.waitForFunction(() => !document.querySelector("#text-current").readOnly);
    assert.equal(await page.innerText("#editState"),"已暂存","Scrolling must not cancel the post-save review refresh");
    await page.fill("#text-current","A second save");
    await page.keyboard.press("Control+s");
    await page.locator(".data-row.active").filter({hasText:"A second save"}).waitFor();
    await page.waitForFunction(() => document.querySelector("#editState").textContent === "已暂存");
    await page.fill("#query","Expedition at scale");
    await page.waitForFunction(() => document.querySelector("#detailKey").textContent === "region042.entry_42000");
    await page.check("#autosave");
    await page.locator("#rows .active .cell").last().dblclick();
    const inline = page.locator("#rows .cell input");
    await inline.fill("Updated at scale");
    await page.waitForFunction(() => document.querySelector("#editState").textContent === "已自动保存",null,{timeout:30000});
    assert.equal(await page.inputValue("#query"),"");
    assert.ok(await page.locator("#viewport").evaluate(view => {
        const input = view.querySelector(".cell input:focus");
        if (!input) return false;
        const bounds = view.getBoundingClientRect(), cell = input.getBoundingClientRect();
        return cell.top >= bounds.top && cell.bottom <= bounds.bottom;
    }),"The inline editor must stay visible when a search expands back to 60,000 messages");
    await inline.press("Enter");
    assert.equal(await page.innerText("#rows .active .key"),"region042.entry_42000");
    console.log("60,000-message virtual scroll, last row, exact search and draft save passed.");
}

async function main() {
    fs.cpSync(path.join(root, "samples/LocalizationData"), project, { recursive: true, filter: p => path.basename(p) !== ".loc" });
    const configPath = path.join(project, "loc.json");
    const config = read(configPath);
    config.ai = { roles: { translator: "writer", reviewer: "checker", linter: "linter" } };
    write(configPath, config);
    server.listen(0, "127.0.0.1");
    await once(server, "listening");
    // Settings without these entries would find a real CLI through PATH.
    const absent = {executable:path.join(work,"absent-tool")};
    write(studioProviders,{codex:absent,"claude-code":absent,
        "custom-api":{baseUrl:"http://127.0.0.1:"+server.address().port+"/studio"}});
    const local = "http://127.0.0.1:"+server.address().port;
    write(incompleteProviders,{codex:absent,"claude-code":absent,chatgpt:{apiKey:"fixture",baseUrl:local},
        openrouter:{apiKey:"fixture",baseUrl:local,model:"fixture"}});
    const engine = {chrome:chromium, firefox, webkit}[process.env.LOCC_STUDIO_BROWSER || "chrome"];
    const chrome = process.env.CHROME_BIN || "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
    const browser = await engine.launch({executablePath:engine === chromium ? chrome : undefined, headless:true});
    try {
        execFileSync(cli,[...prefix,"project", "init","--project",exchangeProject,"--source","ja","--targets","en"]);
        await launch(exchangeProject,browser);
        fs.cpSync(project,contextProject,{recursive:true});
        const shopPath = path.join(contextProject,"messages/shop.json");
        const shop = read(shopPath);
        Object.assign(shop.messages.buy_confirm,{desc:"Confirm <b>purchase</b>",screen:"Checkout"});
        write(shopPath,shop);
        write(path.join(contextProject,"glossary.json"),{schemaVersion:1,terms:[
            {source:"購入",locale:"en",target:"Buy",policy:"preferred"}
        ]});
        execFileSync(cli,[...prefix,"translation", "edit","shop.purchase_success","--project",contextProject,"--locale","en",
            "--slot","candidate","--text","You received {#game:color value=rare}{$itemName}{/game:color}!","--by","fixture"]);
        await launch(contextProject,browser);
        fs.cpSync(project,singleProject,{recursive:true});
        execFileSync(cli,[...prefix,"translation", "clear","menu.play","--project",singleProject,"--locale","en"]);
        await launch(singleProject,browser);
        execFileSync(cli,[...prefix,"project", "review","on","--project",project]);
        execFileSync(cli,[...prefix,"project", "init","--project",emptyProject,"--source","ja","--targets","en"]);
        if (process.platform !== "win32") {
            fs.mkdirSync(headlessTools);
            const config = {};
            for (const [id,name] of [["codex","codex"],["claude-code","claude"],["custom-cli","local tool"]]) {
                const executable = path.join(headlessTools,name);
                fs.copyFileSync(path.join(root,"tools/fixtures/headless.py"),executable);
                fs.chmodSync(executable,0o700);
                config[id] = {executable};
            }
            for (const id of ["chatgpt","anthropic","google-ai","openrouter"]) {
                config[id] = {apiKey:"fixture-only-"+id,baseUrl:"http://127.0.0.1:"+server.address().port};
            }
            config["custom-api"] = {apiKey:"fixture-only-custom-api",baseUrl:"http://127.0.0.1:"+server.address().port+"/custom/v1"};
            write(providersFile,config);
            fs.writeFileSync(path.join(headlessTools,"behavior"),"ok");
            fs.cpSync(project,headlessProject,{recursive:true});
            const headlessConfig = path.join(headlessProject,"loc.json");
            const settings = read(headlessConfig);
            settings.ai.confidentialNamespaces = ["shop"];
            write(headlessConfig,settings);
            execFileSync(cli,[...prefix,"translation", "edit","menu.play","--project",headlessProject,"--locale","en","--text","Begin","--by","fixture"]);
            await launch(headlessProject,browser);
        }
        fs.cpSync(project,localProject,{recursive:true});
        const entries = read(path.join(localProject,"translations/en/shop.json")).entries;
        const purchase = Object.values(entries).find(entry => entry.key === "shop.buy_confirm");
        execFileSync(cli,[...prefix,"translation", "edit",purchase.key,"--project",localProject,"--locale","en",
            "--slot","candidate","--text",purchase.current.text.replaceAll("Buy","Get"),"--by","fixture"]);
        const tests = read(path.join(localProject,"translations/en/test.json")).entries;
        const literal = Object.values(tests).find(entry => entry.key === "test.literal");
        execFileSync(cli,[...prefix,"translation", "edit",literal.key,"--project",localProject,"--locale","en",
            "--text",literal.current.text.replace(/\r?\n/g,"\r\n"),"--by","fixture"]);
        fs.cpSync(project,suggestionProject,{recursive:true});
        execFileSync(cli,[...prefix,"translation", "clear","menu.play","--project",suggestionProject,"--locale","en"]);
        await launch(suggestionProject,browser);
        await launch(localProject, browser);
        await launch(emptyProject, browser);
        await launch(project, browser);
        if (process.argv[2]) {
            const copy = path.join(work, "scale");
            fs.cpSync(path.resolve(process.argv[2]), copy, {recursive:true,filter:p => path.basename(p) !== ".loc"});
            execFileSync(cli,[...prefix,"project", "review","on","--project",copy]);
            await launch(copy, browser);
        }
    } finally {
        await browser.close();
    }
}

main().catch(error => {
    console.error(error);
    process.exitCode = 1;
}).finally(() => {
    server.closeAllConnections();
    server.close();
    fs.rmSync(work, { recursive: true, force: true });
});
