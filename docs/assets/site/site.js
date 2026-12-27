// Conveniences only: every page can be read without this script.
(() => {
  const root = document.documentElement;
  root.classList.add("js");

  // Theme: follows the system until the visitor chooses one.
  const button = document.querySelector(".theme");
  const system = matchMedia("(prefers-color-scheme: dark)");
  const isDark = () => (root.dataset.theme ?? (system.matches ? "dark" : "light")) === "dark";
  const label = () => { button.textContent = isDark() ? "Light" : "Dark"; button.setAttribute("aria-label", `Switch to the ${isDark() ? "light" : "dark"} theme`); };
  button.addEventListener("click", () => {
    root.dataset.theme = isDark() ? "light" : "dark";
    try { localStorage.setItem("theme", root.dataset.theme); } catch { /* Storage can be switched off. */ }
    label();
  });
  system.addEventListener("change", label);
  label();

  // Colours for code.
  const words = {
    ldql: /^(?:FROM|LAST|SINCE|UNTIL|EXTRACT|USING|REGEX|JSONPATH|LET|WHERE|CORRELATE|SEQUENCE|GROUP|AGGREGATE|SELECT|ORDER|LIMIT|BY|AS|ASC|DESC|WITHIN|TOLERANCE|OVERLAPPING|STRICT|THEN|ALL|ANY|OF|OPTIONAL|NOT|REPEAT|TO|FIND|COMPLETE|INCOMPLETE|AND|OR|IN|BETWEEN|IS|NULL|CONTAINS|MATCHES|STARTS|ENDS|WITH|TRUE|FALSE)$/,
    csharp: /^(?:public|private|internal|sealed|class|const|string|int|void|new|return|yield|null|true|false|get|init|using|is|static|readonly|await|async|foreach|in|if|var)$/,
  };
  const token = /(\/\/[^\n]*|--[^\n]*)|("(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(\b\d+(?:\.\d+)?(?:ms|s|m|h|d)?\b)|([A-Za-z_]\w*)/g;
  for (const code of document.querySelectorAll("code.ldql, code.csharp")) {
    const text = code.textContent, known = words[code.className], parts = document.createDocumentFragment();
    let end = 0;
    const add = (value, name) => {
      if (!name) { parts.append(value); return; }
      const span = document.createElement("span");
      span.className = name;
      span.textContent = value;
      parts.append(span);
    };
    for (const m of text.matchAll(token)) {
      add(text.slice(end, m.index));
      add(m[0], m[1] ? "c" : m[2] ? "s" : m[3] ? "n" : known.test(m[4]) ? "k" : "");
      end = m.index + m[0].length;
    }
    add(text.slice(end));
    code.replaceChildren(parts);
  }

  // Copy buttons.
  for (const block of document.querySelectorAll(".code")) {
    if (!navigator.clipboard) break;
    const copy = document.createElement("button");
    copy.type = "button";
    copy.className = "copy";
    copy.textContent = "Copy";
    copy.addEventListener("click", async () => {
      try { await navigator.clipboard.writeText(block.querySelector("pre").textContent.trim()); copy.textContent = "Copied"; }
      catch { copy.textContent = "Not allowed"; }
      setTimeout(() => { copy.textContent = "Copy"; }, 1600);
    });
    block.append(copy);
  }

  // Pictures open above the page instead of leaving it.
  const viewer = document.createElement("dialog");
  viewer.className = "viewer";
  const picture = document.createElement("img"), close = document.createElement("button");
  close.type = "button";
  close.textContent = "Close";
  viewer.append(picture, close);
  viewer.addEventListener("click", () => viewer.close());
  document.body.append(viewer);
  for (const link of document.querySelectorAll("a.shot")) {
    link.addEventListener("click", e => {
      if (e.ctrlKey || e.metaKey || e.shiftKey) return;
      e.preventDefault();
      picture.src = link.href;
      picture.alt = link.querySelector("img").alt;
      viewer.showModal();
    });
  }

  // Contents of the guide pages: open on wide screens, and the current section is marked.
  const contents = document.querySelector(".toc details");
  if (!contents) return;
  const wide = matchMedia("(min-width: 901px)");
  const fit = () => { contents.open = wide.matches; };
  wide.addEventListener("change", fit);
  fit();
  const links = [...contents.querySelectorAll("a")];
  const heads = links.map(a => document.getElementById(a.hash.slice(1)));
  let waiting = false;
  const mark = () => {
    waiting = false;
    const atEnd = innerHeight + scrollY >= document.body.scrollHeight - 4;
    const current = atEnd ? heads.length - 1 : Math.max(0, heads.findLastIndex(h => h.getBoundingClientRect().top < innerHeight * .3));
    links.forEach((a, i) => a.classList.toggle("here", i === current));
  };
  addEventListener("scroll", () => { if (!waiting) { waiting = true; requestAnimationFrame(mark); } }, { passive: true });
  mark();
})();
