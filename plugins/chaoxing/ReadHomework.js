(() => {
    const text = element => (element?.textContent ?? "").replace(/\s+/g, " ").trim();
    const list = document.querySelector("ul.nav");
    const rows = Array.from(list?.querySelectorAll("li[data]") ?? [], row => {
        const entry = row.querySelector('[role="option"]') ?? row;
        const title = entry.querySelector("p");
        const status = entry.querySelector("span.status") ?? entry.querySelector("span");
        const course = status?.nextElementSibling;
        return {
            Title: title?.getAttribute("title") || text(title),
            Course: course?.getAttribute("title") || text(course),
            Status: text(status),
            Remaining: text(entry.querySelector(".fr")),
            Link: row.getAttribute("data") ?? ""
        };
    });
    return {
        RequiresLogin: Boolean(document.querySelector("#loginBtn") &&
            document.querySelector("#phone, #pwd, #uname")),
        Valid: rows.some(row => row.Title && row.Status)
            || (list !== null && rows.length === 0)
            || /暂无作业|暂无数据|没有作业/.test(document.body?.innerText ?? ""),
        Rows: rows
    };
})();
