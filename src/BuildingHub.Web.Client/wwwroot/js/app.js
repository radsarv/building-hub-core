// The browser side of Session/BrowserPage.cs. Loaded from this site only (script-src 'self').
window.buildingHub = {
  // Language and direction on the html element (R-0018 NFR-1); Persian digit shapes drawn by the font (ADR 0019).
  setDocument(lang, dir, persianDigits) {
    const root = document.documentElement;
    root.lang = lang;
    root.dir = dir;
    root.classList.toggle("persian-digits", persianDigits);
  },
  read(key) {
    try { return window.localStorage.getItem(key); } catch { return null; }
  },
  store(key, value) {
    try { window.localStorage.setItem(key, value); } catch { /* storage switched off: not remembered */ }
  },
  focus(id) {
    const element = document.getElementById(id);
    if (element) element.focus();
  },
  async copy(text) {
    try { await navigator.clipboard.writeText(text); return true; } catch { return false; }
  },
  // Sharing has to follow the click within seconds; when the browser refuses because it took longer, the file is
  // downloaded like in browsers that cannot share files.
  async share(bytes, name, type) {
    const file = new File([bytes], name, { type });
    if (navigator.canShare && navigator.canShare({ files: [file] })) {
      try {
        await navigator.share({ files: [file] });
        return "shared";
      } catch (error) {
        if (error.name === "AbortError") return "cancelled";
      }
    }
    const link = document.createElement("a");
    link.href = URL.createObjectURL(file);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 60000);
    return "downloaded";
  },
  // The fragment never reaches the server or its logs; the reset link keeps its token there.
  fragment() {
    return window.location.hash.replace(/^#/, "");
  },
};
