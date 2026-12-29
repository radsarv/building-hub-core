// Prototype behaviour only (UX-03) for the M5 pages: the reports in the menu, and the person a state is seen by.
// Not product code. Load it after ../m4/m4.js and before ../m1/proto.js.
// data-as-<person>="state state" on the body shows those states with that person's own menu.
(() => {
  const current = () => document.body.dataset.menu || document.body.dataset.page;
  const link = (href, fa, en) => `<a href="${href}" ${href === current() ? 'aria-current="page"' : ""} data-en="${en}">${fa}</a>`;
  const group = (fa, en) => `<div class="group" data-en="${en}">${fa}</div>`;
  const reports = () => link("reports.html", "گزارش‌ها", "Reports");
  const all = () => link("reports.html", "همهٔ گزارش‌ها", "All reports");
  const mine = () => group("واحد من", "My home") + link("../m4/my-home.html", "واحدهای من", "My apartments") +
    group("ساختمان", "Building") + reports() + link("../m2/active-rules.html", "قواعد جاری", "Rules in force");
  const people = {
    member: { person: ["سن", "SS", "سارا نمونه", "Sara Sample", "ساکن", "Resident"], menu: mine },
    former: { person: ["نآ", "NA", "نیما آزمایشی", "Nima Azmayeshi", "ساکن پیشین", "Former resident"], menu: mine },
    owner: { person: ["پن", "PS", "پروین نمونه", "Parvin Sample", "مالک", "Owner"], menu: mine },
    past: {
      person: ["بن", "BS", "بابک نمونه", "Babak Sample", "مدیر پیشین", "Past manager"],
      menu: () => group("گزارش", "Reports") + all() + group("شارژ و هزینه", "Charges and spending") + link("../m3/manager-account.html", "حساب مدیر", "Manager's account") +
        group("حسابداری", "Accounting") + link("../m2/journal.html", "دفتر روزنامه", "Journal") + link("../m2/accounts.html", "حساب‌ها", "Accounts") + link("../m2/fiscal-years.html", "سال‌های مالی", "Fiscal years") +
        group("ساختمان", "Building") + link("../m2/active-rules.html", "قواعد جاری", "Rules in force"),
    },
  };

  document.addEventListener("DOMContentLoaded", () => {
    const body = document.body;
    if (!body.dataset.page) return;
    const nav = document.querySelector("nav.side");
    nav.querySelectorAll(":scope > div").forEach(menu => {
      // The M4 menu links to pages of its own folder.
      menu.querySelectorAll("a").forEach(a => {
        const href = a.getAttribute("href");
        if (/^[a-z-]+\.html$/.test(href)) a.setAttribute("href", "../m4/" + href);
      });
      const spending = [...menu.querySelectorAll(".group")].find(g => g.dataset.en === "Charges and spending");
      const auditor = menu.dataset.state === "reader";
      if (spending) spending.insertAdjacentHTML("beforebegin", group("گزارش", "Reports") + all() + (auditor ? "" : link("statements.html", "صورت‌حساب‌ها", "Statements")));
      else [...menu.querySelectorAll(".group")].find(g => g.dataset.en === "Building")?.insertAdjacentHTML("afterend", reports());
    });

    const states = (document.querySelector(".proto-bar").dataset.states || "").split(" ");
    const user = document.querySelector(".top-bar .user");
    const usual = nav.querySelector(":scope > div");
    const taken = [];
    for (const [key, { person: [faInitials, enInitials, faName, enName, faRole, enRole], menu }] of Object.entries(people)) {
      const shown = body.dataset["as" + key[0].toUpperCase() + key.slice(1)];
      if (!shown) continue;
      taken.push(...shown.split(" "));
      user.insertAdjacentHTML("afterend", `<span class="user" data-state="${shown}"><span class="avatar" aria-hidden="true" data-en="${enInitials}">${faInitials}</span> <span data-en="${enName}">${faName}</span> <span class="badge" data-en="${enRole}">${faRole}</span></span>`);
      nav.insertAdjacentHTML("beforeend", `<div style="display: contents" data-state="${shown}">${menu()}${group("حساب من", "My account")}${link("../m1/account.html", "تنظیمات من", "My settings")}${link("../m1t/feedback.html", "بازخورد", "Feedback")}</div>`);
    }
    if (taken.length) {
      const rest = states.filter(s => s !== "reader" && !taken.includes(s)).join(" ");
      user.dataset.state = rest;
      usual.dataset.state = rest;
    }
  });
})();
