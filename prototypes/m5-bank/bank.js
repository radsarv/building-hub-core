// Prototype behaviour only (UX-03) for the pages of the bank data: their entry in the menu.
// Not product code. Load it after ../m5/m5.js and before ../m1/proto.js.
// data-waiting on the body is the number of transactions to review that the menu shows.
document.addEventListener("DOMContentLoaded", () => {
  const body = document.body;
  if (!body.dataset.page) return;
  const current = body.dataset.menu || body.dataset.page;
  document.querySelectorAll("nav.side > div").forEach(menu => {
    menu.querySelectorAll("a").forEach(a => {
      // The M5 menu links to pages of its own folder.
      const href = a.getAttribute("href");
      if (/^[a-z-]+\.html$/.test(href)) a.setAttribute("href", "../m5/" + href);
    });
    const auditor = menu.dataset.state === "reader";
    const count = auditor ? "" : ` <span class="count">${body.dataset.waiting || 9}<span class="sr-only" data-en=" to review"> برای بررسی</span></span>`;
    menu.querySelector('a[href="../m3/money.html"]')?.insertAdjacentHTML("afterend",
      `<a href="bank-rows.html"><span data-en="Bank transactions">گردش بانک</span>${count}</a>`);
    menu.querySelectorAll("a").forEach(a => {
      if (a.getAttribute("href") === current) a.setAttribute("aria-current", "page");
    });
  });
});
