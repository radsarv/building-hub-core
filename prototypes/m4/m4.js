// Prototype behaviour only (UX-03) for the M4 pages: their menu entries, and the person a state is seen by.
// Not product code. Load it after ../m3/m3.js and before ../m1/proto.js.
// data-as-<person>="state state" on the body shows those states as that person instead of the page's usual user.
(() => {
  const current = () => document.body.dataset.menu || document.body.dataset.page;
  const link = (href, fa, en, count) =>
    `<a href="${href}" ${href === current() ? 'aria-current="page"' : ""}><span data-en="${en}">${fa}</span>${count ? ` <span class="count">${count}<span class="sr-only" data-en=" waiting"> در انتظار</span></span>` : ""}</a>`;
  const people = {
    nima: ["نآ", "NA", "نیما آزمایشی", "Nima Azmayeshi", "ساکن پیشین", "Former resident"],
    zahra: ["زن", "ZS", "زهرا نمونه", "Zahra Sample", "ساکن", "Resident"],
    leila: ["لآ", "LA", "لیلا آزمایشی", "Leila Azmayeshi", "مالک", "Owner"],
  };

  document.addEventListener("DOMContentLoaded", () => {
    if (!document.body.dataset.page) return;
    document.querySelectorAll("nav.side > div").forEach(menu => {
      menu.querySelectorAll("a").forEach(a => {
        const href = a.getAttribute("href");
        // The M3 menu links to pages of its own folder; "My apartments" is replaced by the one with debts.
        if (/^[a-z-]+\.html$/.test(href)) a.setAttribute("href", "../m3/" + href);
        if (href === "../m1/my-home.html") a.outerHTML = link("my-home.html", "واحدهای من", "My apartments");
      });
      const spending = [...menu.querySelectorAll(".group")].find(g => g.dataset.en === "Charges and spending");
      if (!spending) return;
      spending.insertAdjacentHTML("beforebegin", '<div class="group" data-en="Payments and debts">پرداخت و بدهی</div>' +
        link("claims.html", "پرداخت‌های اعلام‌شده", "Claims", 3) + link("payments.html", "پرداخت‌ها", "Payments") +
        link("debts.html", "بدهی و پیش‌پرداخت", "Debts and credit") + link("to-settle.html", "تسویه‌نشده‌ها", "To settle"));
    });

    const user = document.querySelector(".top-bar .user");
    const all = (document.querySelector(".proto-bar").dataset.states || "").split(" ");
    const taken = [];
    for (const [key, [faInitials, enInitials, faName, enName, faRole, enRole]] of Object.entries(people)) {
      const states = document.body.dataset["as" + key[0].toUpperCase() + key.slice(1)];
      if (!states) continue;
      taken.push(...states.split(" "));
      user.insertAdjacentHTML("afterend", `<span class="user" data-state="${states}"><span class="avatar" aria-hidden="true" data-en="${enInitials}">${faInitials}</span> <span data-en="${enName}">${faName}</span> <span class="badge" data-en="${enRole}">${faRole}</span></span>`);
    }
    if (taken.length) user.dataset.state = all.filter(s => !taken.includes(s)).join(" ");
  });
})();
