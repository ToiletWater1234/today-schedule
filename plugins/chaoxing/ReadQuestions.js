(() => {
    const attachments = new Map();
    const allowed = url => url.protocol === "https:" &&
        (url.hostname === "chaoxing.com" || url.hostname.endsWith(".chaoxing.com"));
    const urlFor = raw => {
        try {
            const url = new URL(raw, document.baseURI);
            if (url.protocol === "http:" && (url.hostname === "chaoxing.com" || url.hostname.endsWith(".chaoxing.com")))
                url.protocol = "https:";
            return allowed(url) ? url : null;
        } catch {
            return null;
        }
    };
    const add = (raw, name, figure = false) => {
        if (!raw || raw === "#") return null;
        const url = urlFor(raw);
        if (!url) return null;
        if (!attachments.has(url.href)) {
            const filename = name?.trim() || (url.pathname.split("/").pop() || "");
            attachments.set(url.href, { Url: url.href, Name: filename || "附件" });
        }
        const entry = attachments.get(url.href);
        if (figure && !entry.Reference) {
            let hash = 2166136261;
            for (const character of url.href)
                hash = Math.imul(hash ^ character.charCodeAt(0), 16777619);
            entry.Reference = "图" + (hash >>> 0).toString(16).padStart(8, "0");
        }
        return entry;
    };
    const clean = value => (value ?? "").replace(/[\t\u00a0 ]+/g, " ").replace(/\n{3,}/g, "\n\n").trim();
    const textOf = (element, withImages) => {
        if (!element) return "";
        const clone = element.cloneNode(true);
        clone.querySelectorAll("input:not([type='hidden']):not([type='button'])").forEach(input =>
            input.replaceWith(document.createTextNode(" ____ ")));
        clone.querySelectorAll("script,style,textarea,input,iframe,[hidden],.answerAnalysis,.rightAnswer,.referenceAnswer").forEach(el => el.remove());
        for (const image of clone.querySelectorAll("img")) {
            const figure = withImages && add(image.getAttribute("data-src") || image.getAttribute("src"), image.title || image.alt, true);
            const formula = image.getAttribute("data-latex") || image.getAttribute("alt") || "";
            const caption = figure ? " [题图 " + figure.Reference + "] " : formula ? "" : " [图无法读取] ";
            image.replaceWith(document.createTextNode((formula ? " " + formula + " " : "") + caption));
        }
        clone.querySelectorAll("br").forEach(br => br.replaceWith(document.createTextNode("\n")));
        clone.querySelectorAll("p,div,li").forEach(el => el.append(document.createTextNode("\n")));
        return clean(clone.textContent);
    };
    const questions = [];
    const scopes = [document];
    for (const frame of document.querySelectorAll("iframe")) {
        try { if (frame.contentDocument?.body && frame.contentDocument.location.origin === location.origin) scopes.push(frame.contentDocument); }
        catch {}
    }
    const selector = "div.questionLi, div[id^='question']:has(.Zy_TItle), div.pad30:has(h2.titType)";
    let blocked = false;
    let next = "";
    const descriptions = [];
    for (const scope of scopes) {
        const candidates = Array.from(scope.querySelectorAll(selector)).filter(node => !node.querySelector(selector));
        for (const node of candidates) {
            const stemNode = node.querySelector(".timuStyle, .mark_name, .Zy_TItle, .questionTitle, .questionStem");
            if (!stemNode) continue;
            if (node.querySelector("[class*='cxsecret']") || /[\uE000-\uF8FF]/.test(stemNode.textContent ?? "")) {
                blocked = true;
                continue;
            }
            const heading = textOf(node.querySelector("h2.titType"), false);
            const stem = textOf(stemNode, true);
            if (!stem) continue;
            const choices = Array.from(node.querySelectorAll(".Answer.workTextWrap, .stem_answer .answerBg, .Zy_ulTop > li, .stem_answer li"))
                .filter(option => !option.querySelector(".answerBg"));
            const options = Array.from(new Set(choices.map((option, index) => {
                const label = option.querySelector(".num_option, .choose");
                const explicit = [label?.textContent, label?.getAttribute("data")]
                    .map(value => (value || "").trim().match(/^([A-Z])[.、．:：]?$/i))
                    .find(Boolean);
                const choiceQuestion = /单选|多选|不定项|选择题/.test(heading + " " + stem);
                const letter = explicit ? explicit[1].toUpperCase() :
                    choiceQuestion && index < 26 ? String.fromCharCode(65 + index) : "";
                const choice = textOf(option.querySelector(".centerSpan, .after, .answer_p") || option, true);
                if (!choice) return "";
                return letter && !choice.startsWith(letter + ".") && !choice.startsWith(letter + "、") ? letter + ". " + choice : choice;
            }).filter(Boolean)));
            questions.push((heading ? heading + "\n" : "") + stem + (options.length ? "\n" + options.join("\n") : ""));
        }
        for (const section of scope.querySelectorAll(".workContent,.homeworkContent,.workDescription,.workExplain,.jobDescription,.attachment,.attachList,.workAttach")) {
            const value = textOf(section, false);
            if (value && value.length <= 12000) descriptions.push(value);
        }
        for (const frame of scope.querySelectorAll("iframe.attach-iframe[objectid]")) {
            if (frame.closest("textarea, [contenteditable='true'], .ueditor, .edui-editor")) continue;
            const objectId = frame.getAttribute("objectid");
            const view = urlFor(frame.getAttribute("src"));
            if (!view || !/\/ananas\/common-modules\/attachment\//.test(view.pathname) ||
                !/^[a-zA-Z0-9_-]{8,128}$/.test(objectId)) continue;
            const permission = scope.querySelector("#allowDownloadAttachment")?.value;
            if (permission && permission !== "1") {
                blocked = true;
                continue;
            }
            const name = frame.getAttribute("filename") || frame.getAttribute("name") || "学习通附件";
            const catalog = new URL("/ananas/status/" + objectId, view.origin).href;
            attachments.set(catalog, { Url: catalog, Name: name, Catalog: true });
        }
        for (const link of scope.querySelectorAll("a[href], [data-url], [data-downloadurl], [download]")) {
            const raw = link.getAttribute("data-downloadurl") || link.getAttribute("data-url") || link.getAttribute("href");
            const name = clean(link.getAttribute("download") || link.getAttribute("title") || link.textContent);
            const filename = /\.(pdf|docx?|pptx?|xlsx?|txt|md|csv|tsv|png|jpe?g|webp|zip)(?:[?#\s]|$)/i;
            if (filename.test(name) || filename.test(raw ?? "") ||
                (link.closest(".attachment,.attachList,.workAttach,.file-list,[class*='attachment']") && /附件|下载|查看/.test(name)))
                add(raw, name);
            const url = urlFor(raw);
            if (!next && url && /\/work\/(dowork|dohomeworknew)\/?$/i.test(url.pathname) &&
                !/计时|考试|立即开始|开始作答/.test(name)) next = url.href;
        }
    }
    const visible = clean(document.body?.innerText);
    const isTimed = /限时|考试|答题时长|作答时长|答题用时|开始后.*计时|倒计时/.test(visible);
    let resumePage = "";
    if (!isTimed && /\/work\/phone\/task-work\/?$/i.test(location.pathname)) {
        const entry = [...document.querySelectorAll("button,input[type='button'],a")].find(element =>
            /^(开始答题|继续答题)$/.test(clean(element.value || element.textContent)));
        if (entry) {
            const resuming = clean(entry.value || entry.textContent) === "继续答题";
            const href = urlFor(entry.getAttribute("href"));
            if (resuming && href && /\/work\/(?:phone\/dohomework|dowork|dohomeworknew)\/?$/i.test(href.pathname))
                resumePage = href.href;
            for (const script of document.querySelectorAll("script:not([src])")) {
                const target = /location\.origin\s*\+\s*_CP_\s*\+\s*(['"])(\/work\/phone\/doHomeWork\?[^'"\r\n]+)\1/i
                    .exec(script.textContent);
                if (!target) continue;
                const path = location.pathname.split("/work/")[0] + target[2];
                const url = urlFor(path);
                if (url) {
                    if (!next) next = url.href;
                    if (resuming && !resumePage) resumePage = url.href;
                }
                break;
            }
        }
    }
    const description = [...new Set(descriptions)].join("\n\n");
    const fileAssignment = /提交附件|上传附件|上传文件|展示汇报|小组展示|presentation|提交\s*PPT/i.test(description || visible);
    const pureFile = fileAssignment && !questions.length && !attachments.size && !blocked && !next;
    const card = clean(document.querySelector(".spancard")?.textContent).match(/(\d+)\s*\/\s*(\d+)/);
    const declaredTotal = clean(document.querySelector(".zwork_info")?.textContent).match(/共包含\s*(\d+)\s*道题/);
    let pageAddress = "";
    if (card && Number(card[2]) > 1 && /\/work\/phone\/doHomeWork\/?$/i.test(location.pathname) && !isTimed) {
        // Use the read-only page URL. The site's Next button also saves the current answer.
        const current = new URL(location.href);
        const nativePath = typeof _HOST_CP2_ === "string" ? urlFor(_HOST_CP2_ + "/work/phone/doHomeWork") : null;
        const url = nativePath ?? new URL(current.pathname, current.origin);
        const answer = document.querySelector("#workRelationAnswerId")?.value || current.searchParams.get("workAnswerId");
        const signature = document.querySelector("#enc")?.value || current.searchParams.get("enc");
        if (answer && /^[1-9]\d*$/.test(answer) && signature) {
            url.searchParams.set("workAnswerId", answer);
            url.searchParams.set("enc", signature);
            for (const [name, id] of [["courseId", "courseId"], ["classId", "classId"],
                ["workId", "workRelationId"], ["knowledgeid", "knowledgeid"]]) {
                const value = document.getElementById(id)?.value || current.searchParams.get(name);
                if (value) url.searchParams.set(name, value);
            }
            url.searchParams.set("mooc", current.searchParams.get("mooc") || "1");
            url.searchParams.set("source", "0");
            pageAddress = url.href;
        }
    }
    return {
        Questions: questions, Attachments: [...attachments.values()], Description: description,
        Blocked: blocked || questions.some(value => value.includes("[图无法读取]")), NonQuestion: pureFile,
        Next: next, ResumePage: resumePage, QuestionTotal: Number(card?.[2] || declaredTotal?.[1] || 0),
        QuestionPage: Number(card?.[1] || 0), PageAddress: pageAddress
    };
})();
