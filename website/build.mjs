// Builds the OfficeSight website into ./public: every page gets the same header and footer,
// structured data, Open Graph tags, and the sitemap, robots.txt and llms.txt are generated.
// Run: node build.mjs     (then: firebase deploy --only hosting:officesight)
import { readFileSync, writeFileSync, mkdirSync, existsSync, statSync, copyFileSync } from "node:fs";
import { createHash } from "node:crypto";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { inflateRawSync } from "node:zlib";

const here = dirname(fileURLToPath(import.meta.url));
const CSS_HASH = createHash("sha256").update(readFileSync(join(here, "src", "site.css"))).digest("hex").slice(0, 10);   // new file name on every change, so browsers never keep an old look
const pub = join(here, "public");
const SITE = "https://officesight-app.web.app";
const VERSION = "1.4.0";          // Windows apps
const MOBILE_VERSION = "1.3.0";   // Mac and Android apps (the 1.4 office tools come to them next)
const RELEASED = "2026-12-17";
const CONTACT_EMAIL = process.env.CONTACT_EMAIL || "";   // shown on the contact page only when set

// ---------- downloads (a file that isn't in public/downloads yet shows as "on its way") ----------
const dl = (file) => {
  const p = join(pub, "downloads", file);
  if (!existsSync(p)) return null;
  const mb = statSync(p).size / 1048576;
  const v = (file.match(/-(\d+\.\d+\.\d+)-/) || [])[1] || VERSION;
  return { version: v, href: `/downloads/${file}`, size: mb < 1 ? `${Math.max(1, Math.round(mb * 1024))} KB` : `${mb.toFixed(1)} MB` };
};
// ---------- unsigned Windows programs must not go on the website ----------
// Windows 11 Smart App Control blocks unsigned programs and SmartScreen warns about them, and an unsigned download
// can't be told apart from a tampered one. Every .exe inside a Windows zip must carry an Authenticode signature
// (made by build.ps1 -release). This checks the signature is present; Windows checks that it is valid.
// Set ALLOW_UNSIGNED=1 only for a private test build that is never deployed.
function zipEntries(buf) {
  let eocd = -1;
  for (let i = buf.length - 22; i >= Math.max(0, buf.length - 65557); i--) if (buf.readUInt32LE(i) === 0x06054b50) { eocd = i; break; }
  if (eocd < 0) throw new Error("not a zip file");
  const count = buf.readUInt16LE(eocd + 10);
  let p = buf.readUInt32LE(eocd + 16);
  const out = [];
  for (let n = 0; n < count; n++) {
    if (buf.readUInt32LE(p) !== 0x02014b50) throw new Error("damaged zip directory");
    const method = buf.readUInt16LE(p + 10), csize = buf.readUInt32LE(p + 20);
    const nameLen = buf.readUInt16LE(p + 28), extraLen = buf.readUInt16LE(p + 30), commentLen = buf.readUInt16LE(p + 32);
    const local = buf.readUInt32LE(p + 42);
    const name = buf.toString("utf8", p + 46, p + 46 + nameLen);
    out.push({ name, read: () => {
      const start = local + 30 + buf.readUInt16LE(local + 26) + buf.readUInt16LE(local + 28);
      const raw = buf.subarray(start, start + csize);
      if (method === 0) return raw;
      if (method === 8) return inflateRawSync(raw);
      throw new Error(`${name}: unsupported compression ${method}`);
    } });
    p += 46 + nameLen + extraLen + commentLen;
  }
  return out;
}
function hasAuthenticode(pe) {
  if (pe.length < 0x40 || pe.toString("latin1", 0, 2) !== "MZ") return false;
  const h = pe.readUInt32LE(0x3c);
  if (h + 24 > pe.length || pe.readUInt32LE(h) !== 0x00004550) return false;
  const opt = h + 24, magic = pe.readUInt16LE(opt);
  const dirs = opt + (magic === 0x20b ? 112 : 96);   // PE32+ or PE32
  const security = dirs + 4 * 8;                      // data directory 4: the certificate table
  return security + 8 <= pe.length && pe.readUInt32LE(security) > 0 && pe.readUInt32LE(security + 4) > 0;
}
for (const zip of [`OfficeSight-Admin-${VERSION}-Windows.zip`, `OfficeSight-Employee-${VERSION}-Windows.zip`]) {
  const p = join(pub, "downloads", zip);
  if (!existsSync(p)) continue;
  const unsigned = zipEntries(readFileSync(p)).filter((e) => /\.exe$/i.test(e.name) && !hasAuthenticode(e.read())).map((e) => e.name);
  if (unsigned.length === 0) continue;
  const text = `${zip} contains unsigned programs: ${unsigned.join(", ")}. Build them with build.ps1 -release (OFFICESIGHT_SIGN_CERT set).`;
  if (process.env.ALLOW_UNSIGNED === "1") console.warn("WARNING: " + text + " Do not deploy this build.");
  else { console.error("ERROR: " + text + " (ALLOW_UNSIGNED=1 skips this for a private test build.)"); process.exit(1); }
}

const files = {
  adminWin: dl(`OfficeSight-Admin-${VERSION}-Windows.zip`),
  employeeWin: dl(`OfficeSight-Employee-${VERSION}-Windows.zip`),
  adminMac: dl(`OfficeSight-Admin-${MOBILE_VERSION}-Mac.zip`),
  employeeMac: dl(`OfficeSight-Employee-${MOBILE_VERSION}-Mac.zip`),
  adminAndroid: dl(`OfficeSight-Admin-${MOBILE_VERSION}-Android.apk`),
  employeeAndroid: dl(`OfficeSight-Employee-${MOBILE_VERSION}-Android.apk`),
};

// ---------- icons (inline SVG, no icon font) ----------
const svg = (d, extra = "") => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"${extra}>${d}</svg>`;
const I = {
  eye: svg('<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>'),
  mouse: svg('<path d="M5 3l14 7-6 2-2 6z"/><path d="M13 13l6 6"/>'),
  files: svg('<path d="M4 7a2 2 0 0 1 2-2h4l2 2h6a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/><path d="M12 11v5M9.5 13.5 12 16l2.5-2.5"/>'),
  tree: svg('<rect x="3" y="3" width="7" height="5" rx="1.5"/><rect x="14" y="10" width="7" height="5" rx="1.5"/><rect x="14" y="17" width="7" height="4" rx="1.5"/><path d="M6.5 8v4.5h7.5M6.5 12.5V19h7.5"/>'),
  shield: svg('<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"/><path d="M9 12l2 2 4-4"/>'),
  chart: svg('<path d="M4 20V10M10 20V4M16 20v-7M22 20H2"/>'),
  camera: svg('<rect x="3" y="6" width="18" height="14" rx="2"/><circle cx="12" cy="13" r="3.5"/><path d="M8 6l1.5-2h5L16 6"/>'),
  bell: svg('<path d="M6 16V11a6 6 0 1 1 12 0v5l1.5 2h-15z"/><path d="M10 20a2 2 0 0 0 4 0"/>'),
  power: svg('<path d="M12 3v8"/><path d="M6.5 6.5a8 8 0 1 0 11 0"/>'),
  chat: svg('<path d="M4 5h16v11H8l-4 4z"/><path d="M8 10h8M8 13h5"/>'),
  lock: svg('<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>'),
  clock: svg('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>'),
  usb: svg('<path d="M12 3v14"/><path d="M9 6l3-3 3 3"/><circle cx="12" cy="19" r="2"/><path d="M12 13l-4-2V9M12 11l4-2V7"/>'),
  laptop: svg('<rect x="5" y="5" width="14" height="10" rx="1.5"/><path d="M2 19h20"/>'),
  windows: svg('<path d="M3 5.5l7.5-1v7H3zM12 4.3L21 3v8.5h-9zM3 12.5h7.5v7L3 18.5zM12 12.5h9V21l-9-1.3z" fill="currentColor" stroke="none"/>'),
  apple: svg('<path d="M16.4 12.6c0-2.4 2-3.5 2-3.6-1.1-1.6-2.8-1.8-3.4-1.8-1.4-.1-2.8.9-3.5.9-.7 0-1.8-.9-3-.8-1.6 0-3 .9-3.8 2.3-1.6 2.8-.4 7 1.2 9.3.8 1.1 1.7 2.4 2.9 2.3 1.2 0 1.6-.7 3-.7s1.8.7 3 .7c1.3 0 2.1-1.1 2.8-2.3.9-1.3 1.3-2.6 1.3-2.6s-2.5-1-2.5-3.7zM14.2 5.6c.6-.8 1.1-1.9 1-3-1 0-2.1.7-2.8 1.5-.6.7-1.1 1.8-1 2.9 1.1.1 2.2-.6 2.8-1.4z" fill="currentColor" stroke="none"/>'),
  check: svg('<path d="M5 12.5l4.5 4.5L19 7.5"/>'),
  info: svg('<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/>'),
  download: svg('<path d="M12 4v11M7 11l5 5 5-5M5 20h14"/>'),
  wake: svg('<path d="M12 3v3M5.6 5.6l2.1 2.1M3 12h3M18 12h3M16.3 7.7l2.1-2.1"/><circle cx="12" cy="14" r="4"/><path d="M8 21h8"/>'),
  globe: svg('<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"/>'),
  menu: svg('<path d="M4 7h16M4 12h16M4 17h16"/>', ' width="20" height="20"'),
  chevron: svg('<path d="M6 9l6 6 6-6"/>', ' class="chev"'),
  android: svg('<path d="M7.2 9.5h9.6a1 1 0 0 1 1 1V17a1 1 0 0 1-1 1h-.9v2.3a1.2 1.2 0 0 1-2.4 0V18h-3v2.3a1.2 1.2 0 0 1-2.4 0V18h-.9a1 1 0 0 1-1-1v-6.5a1 1 0 0 1 1-1zM4.8 9.8a1.2 1.2 0 0 1 1.2 1.2v4.2a1.2 1.2 0 0 1-2.4 0V11a1.2 1.2 0 0 1 1.2-1.2zm14.4 0a1.2 1.2 0 0 1 1.2 1.2v4.2a1.2 1.2 0 0 1-2.4 0V11a1.2 1.2 0 0 1 1.2-1.2zM7.3 8.6a4.8 4.8 0 0 1 2.3-3.4l-.9-1.6a.3.3 0 0 1 .5-.3l.9 1.6a5 5 0 0 1 3.8 0l.9-1.6a.3.3 0 0 1 .5.3l-.9 1.6a4.8 4.8 0 0 1 2.3 3.4zM10 6.6a.6.6 0 1 0 0 1.2.6.6 0 0 0 0-1.2zm4 0a.6.6 0 1 0 0 1.2.6.6 0 0 0 0-1.2z" fill="currentColor" stroke="none"/>'),
  arrow: svg('<path d="M5 12h14M13 6l6 6-6 6"/>', ' class="arrow"'),
  moon: svg('<path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"/>', ' class="moon"'),
  sun: svg('<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>', ' class="sun"'),
};

// The OfficeSight mark: a rounded square with a lens cut out. Takes the text colour, so it is black on light and white on dark.
const LOGO = `<svg viewBox="0 0 32 32" aria-hidden="true"><path fill="currentColor" fill-rule="evenodd" d="M8 0h16a8 8 0 0 1 8 8v16a8 8 0 0 1-8 8H8a8 8 0 0 1-8-8V8a8 8 0 0 1 8-8zM16 6.5a9.5 9.5 0 1 0 0 19a9.5 9.5 0 1 0 0-19zM16 9.5a6.5 6.5 0 1 1 0 13a6.5 6.5 0 1 1 0-13zM16 13a3 3 0 1 0 0 6a3 3 0 1 0 0-6z"/></svg>`;

// ---------- shared chrome ----------
const NAV = [
  ["/features", "Features"],
  ["/download", "Download"],
  ["/setup", "Setup guide"],
  ["/security", "Security"],
  ["/faq", "FAQ"],
  ["/changelog", "What's new", "New"],
];

// One menu for every download button: pick your platform, land on its two apps.
const PLATFORMS = [
  ["apple", "macOS (Silicon)", "/download#mac", "mac-arm"],
  ["apple", "macOS (Intel)", "/download#mac", "mac-x86"],
  ["windows", "Windows (x64)", "/download#windows", "win-x86"],
  ["windows", "Windows (ARM)", "/download#windows", "win-arm"],
  ["android", "Android", "/download#android", "android"],
];
let menuCount = 0;
const platformMenu = (label, cls) => {
  const id = "dlm-" + ++menuCount;
  return `<div class="dl-menu">
        <button class="${cls}" type="button" aria-haspopup="menu" aria-expanded="false" aria-controls="${id}">${label}${I.chevron}</button>
        <div class="dl-pop" id="${id}" role="menu" aria-label="Choose your platform" hidden>
          ${PLATFORMS.map(([icon, text, href, os]) => `<a role="menuitem" href="${href}" data-os="${os}">${I[icon]}<span>${text}</span></a>`).join("\n          ")}
        </div>
      </div>`;
};

const header = (path) => `
<a class="skip" href="#main">Skip to content</a>
<header class="header">
  <div class="header-bar">
    <a class="brand" href="/" aria-label="OfficeSight home">${LOGO}OfficeSight</a>
    <nav class="nav" id="nav" aria-label="Main">
      ${NAV.map(([href, text, badge]) => `<a href="${href}"${path === href ? ' aria-current="page"' : ""}>${text}${badge ? `<span class="badge">${badge}</span>` : ""}</a>`).join("\n      ")}
    </nav>
    <div class="header-tools">
      <button class="icon-btn theme-btn" type="button" aria-label="Switch between light and dark">${I.moon}${I.sun}</button>
      <a class="header-link" href="/contact">Contact</a>
      ${platformMenu("Download", "btn btn-primary header-cta")}
      <button class="icon-btn menu-btn" type="button" aria-controls="nav" aria-expanded="false" aria-label="Open menu">${I.menu}</button>
    </div>
  </div>
</header>
<div class="announce"><a href="/setup#wifi"><b>New</b><span>Computers on every office Wi-Fi, in one list</span><span class="go">↗</span></a></div>`;

const footer = `
<footer class="footer">
  <div class="wrap">
    <div class="footer-grid">
      <div>
        <a class="brand" href="/">${LOGO}OfficeSight</a>
        <p class="about">See, help and look after every office computer and phone, Windows, Mac and Android, from one app. Free, private to your office network, and open about what it shows.</p>
      </div>
      <div>
        <h4>Product</h4>
        <ul>
          <li><a href="/features">Features</a></li>
          <li><a href="/download">Download</a></li>
          <li><a href="/features#windows-and-mac">Windows and Mac</a></li>
          <li><a href="/features#android">Android phones</a></li>
          <li><a href="/changelog">What's new</a></li>
        </ul>
      </div>
      <div>
        <h4>Get started</h4>
        <ul>
          <li><a href="/setup">Setup guide</a></li>
          <li><a href="/setup#mac">Setting up a Mac</a></li>
          <li><a href="/setup#employees">Telling your employees</a></li>
          <li><a href="/faq">FAQ</a></li>
        </ul>
      </div>
      <div>
        <h4>Trust</h4>
        <ul>
          <li><a href="/security">Security and privacy</a></li>
          <li><a href="/privacy">Privacy policy</a></li>
          <li><a href="/terms">Terms of use</a></li>
        </ul>
      </div>
      <div>
        <h4>Help</h4>
        <ul>
          <li><a href="/contact">Contact</a></li>
          <li><a href="/setup#troubleshooting">Troubleshooting</a></li>
          <li><a href="/llms.txt">For AI assistants</a></li>
        </ul>
      </div>
    </div>
    <div class="footer-bottom">
      <span>© ${new Date(RELEASED).getFullYear()} OfficeSight. Version ${VERSION}.</span>
      <span>Works on your office network. Nothing is sent to the cloud.</span>
    </div>
    <div class="wordmark" aria-hidden="true"><canvas></canvas><span>OfficeSight</span></div>
  </div>
</footer>`;

const script = `<script>
(() => {
  const t = document.querySelector('.theme-btn');
  if (t) t.addEventListener('click', () => {
    const dark = getComputedStyle(document.documentElement).colorScheme === 'dark';
    const next = dark ? 'light' : 'dark';
    document.documentElement.dataset.theme = next;
    try { localStorage.setItem('theme', next); } catch (e) {}
  });
  const hd = document.querySelector('.header');
  if (hd) { const top = () => hd.classList.toggle('scrolled', window.scrollY > 4); top(); window.addEventListener('scroll', top, { passive: true }); }
  const b = document.querySelector('.menu-btn'), n = document.getElementById('nav');
  if (b && n) b.addEventListener('click', () => { const o = n.classList.toggle('open'); b.setAttribute('aria-expanded', o); b.setAttribute('aria-label', o ? 'Close menu' : 'Open menu'); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && n && n.classList.contains('open')) { n.classList.remove('open'); b.setAttribute('aria-expanded', 'false'); b.focus(); } });
  const els = document.querySelectorAll('.reveal, .showcase');
  if ('IntersectionObserver' in window && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
    const io = new IntersectionObserver(es => es.forEach(e => { if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); } }), { rootMargin: '0px 0px -8% 0px' });
    els.forEach(el => io.observe(el));
  } else els.forEach(el => el.classList.add('in'));
  // Footer: the name drawn in dots; the dots near the pointer darken (a soft spotlight that follows it).
  const wm = document.querySelector('.wordmark'), cv = wm && wm.querySelector('canvas');
  const ctx = cv && cv.getContext && cv.getContext('2d');
  if (ctx) {
    const still = matchMedia('(prefers-reduced-motion: reduce)');
    let dots = new Float32Array(0), W = 0, H = 0, gap = 6, dpr = 1, ink = '#18181b';
    let mx = -1e4, my = -1e4, px = -1e4, py = -1e4, glow = 0, want = 0, raf = 0;
    const prop = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
    const layout = () => {
      const w = wm.clientWidth; if (!w) return;
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      gap = w < 640 ? 4 : 6;
      const off = document.createElement('canvas'), o = off.getContext('2d', { willReadFrequently: true });
      const font = size => '800 ' + size + 'px ' + (prop('--font-display') || 'sans-serif');
      const spacing = size => { if ('letterSpacing' in o) o.letterSpacing = (-0.045 * size) + 'px'; };
      o.font = font(100); spacing(100);
      const size = 100 * w / o.measureText('OfficeSight').width;
      o.font = font(size); spacing(size);
      const m = o.measureText('OfficeSight');
      const top = Math.ceil(m.actualBoundingBoxAscent), bottom = Math.ceil(m.actualBoundingBoxDescent);
      W = w; H = top + bottom + 2;
      off.width = W; off.height = H;
      o.font = font(size); spacing(size); o.textBaseline = 'alphabetic'; o.fillStyle = '#000';
      o.fillText('OfficeSight', (W - m.width) / 2, top + 1);
      const data = o.getImageData(0, 0, W, H).data, list = [];
      for (let y = gap / 2; y < H; y += gap) for (let x = gap / 2; x < W; x += gap)
        if (data[((y | 0) * W + (x | 0)) * 4 + 3] > 110) list.push(x, y);
      dots = new Float32Array(list);
      cv.width = Math.round(W * dpr); cv.height = Math.round(H * dpr);
      cv.style.height = H + 'px';
      ink = prop('--ink') || ink;
      draw();
    };
    const draw = () => {
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, W, H);
      ctx.fillStyle = ink;
      const R = Math.max(110, W * 0.12), r0 = gap * 0.36;
      for (let i = 0; i < dots.length; i += 2) {
        const x = dots[i], y = dots[i + 1], fall = y / H;
        const d = Math.hypot(x - px, y - py), near = d < R ? Math.pow(1 - d / R, 2) * glow : 0;
        ctx.globalAlpha = 0.2 * (1 - 0.65 * fall) + 0.75 * near;
        const r = r0 * (1 - 0.4 * fall) + gap * 0.14 * near;
        ctx.beginPath(); ctx.arc(x, y, r, 0, 6.2832); ctx.fill();
      }
      ctx.globalAlpha = 1;
    };
    const step = () => {
      const k = still.matches ? 1 : 0.2;
      px += (mx - px) * k; py += (my - py) * k; glow += (want - glow) * (still.matches ? 1 : 0.12);
      draw();
      raf = (Math.abs(mx - px) > 0.4 || Math.abs(my - py) > 0.4 || Math.abs(want - glow) > 0.005) ? requestAnimationFrame(step) : 0;
    };
    const kick = () => { if (!raf) raf = requestAnimationFrame(step); };
    const at = e => { const b = cv.getBoundingClientRect(); mx = e.clientX - b.left; my = e.clientY - b.top; };
    cv.addEventListener('pointerenter', e => { at(e); if (glow < 0.05) { px = mx; py = my; } want = 1; kick(); });
    cv.addEventListener('pointermove', e => { at(e); want = 1; kick(); });
    cv.addEventListener('pointerleave', () => { want = 0; kick(); });
    wm.classList.add('live');
    if ('ResizeObserver' in window) new ResizeObserver(layout).observe(wm); else window.addEventListener('resize', layout);
    new MutationObserver(() => { ink = prop('--ink') || ink; draw(); }).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
    matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => { ink = prop('--ink') || ink; draw(); });
    layout();
  }
  // ---------- home page motion (each part runs only where its element exists) ----------
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  // Runs draw(t) every frame while the element is on screen and the tab is visible; once if motion is reduced.
  const animate = (el, draw) => {
    let on = false, raf = 0, seen = true;
    const frame = (t) => { draw(t); raf = on ? requestAnimationFrame(frame) : 0; };
    const sync = () => {
      const want = seen && !document.hidden && !calm.matches;
      if (want && !on) { on = true; if (!raf) raf = requestAnimationFrame(frame); }
      else if (!want) { on = false; if (!raf) requestAnimationFrame(draw); }
    };
    if ('IntersectionObserver' in window) new IntersectionObserver(es => { seen = es[0].isIntersecting; sync(); }).observe(el);
    document.addEventListener('visibilitychange', sync);
    calm.addEventListener('change', sync);
    sync();
    return sync;
  };
  const SPECTRUM = ['#3b82f6', '#06b6d4', '#10b981', '#84cc16', '#f59e0b', '#f43f5e', '#8b5cf6'];

  // Headline types itself. The full text stays in the page for search engines and screen readers.
  const typed = document.querySelector('[data-type]');
  if (typed && !calm.matches) {
    const parts = [...typed.children], texts = parts.map(p => p.textContent);
    typed.setAttribute('aria-label', typed.textContent.replace(/\\s+/g, ' ').trim());
    typed.style.minHeight = typed.offsetHeight + 'px';
    parts.forEach(p => { p.textContent = ''; p.setAttribute('aria-hidden', 'true'); });
    const caret = document.createElement('i'); caret.className = 'caret'; caret.setAttribute('aria-hidden', 'true');
    parts[0].append(caret);
    let pi = 0, ci = 0;
    const tick = () => {
      if (pi >= parts.length) {
        setTimeout(() => { caret.classList.add('gone'); typed.style.minHeight = ''; typed.removeAttribute('aria-label'); parts.forEach(p => p.removeAttribute('aria-hidden')); }, 1600);
        return;
      }
      const p = parts[pi];
      p.textContent = texts[pi].slice(0, ++ci); p.append(caret);
      if (ci >= texts[pi].length) { pi++; ci = 0; setTimeout(tick, 420); }
      else setTimeout(tick, 34 + Math.random() * 46);
    };
    setTimeout(tick, 450);
  }

  // Hero: a field of small coloured dashes that lean towards the pointer (or a slowly wandering point).
  const field = document.querySelector('.hero-x .field'), fg = field && field.getContext && field.getContext('2d');
  if (fg) {
    const host = field.parentElement;
    let W = 0, H = 0, dpr = 1, pts = [], fx = -1, fy = 0, tx = 0, ty = 0, inside = false;
    const layout = () => {
      W = host.clientWidth; H = host.clientHeight; if (!W || !H) return;
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      field.width = Math.round(W * dpr); field.height = Math.round(H * dpr);
      const gap = W < 640 ? 28 : 34; let seed = 11;
      const rnd = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
      pts = [];
      for (let y = gap / 2; y < H; y += gap) for (let x = gap / 2; x < W; x += gap)
        pts.push(x + (rnd() - 0.5) * gap * 0.8, y + (rnd() - 0.5) * gap * 0.8, (rnd() * SPECTRUM.length) | 0, rnd() * 6.283, 0.6 + rnd() * 0.8);
      if (fx < 0) { fx = tx = W / 2; fy = ty = H * 0.6; }
    };
    const draw = (t) => {
      if (!W) return;
      t = t || 0;
      if (!inside) { tx = W / 2 + Math.cos(t / 4300) * W * 0.22; ty = H * 0.62 + Math.sin(t / 3100) * H * 0.16; }
      const k = calm.matches ? 1 : 0.06; fx += (tx - fx) * k; fy += (ty - fy) * k;
      fg.setTransform(dpr, 0, 0, dpr, 0, 0); fg.clearRect(0, 0, W, H);
      fg.lineWidth = 1.6; fg.lineCap = 'round';
      const R = Math.max(W, H) * 0.6, dark = getComputedStyle(document.documentElement).colorScheme === 'dark';
      for (let i = 0; i < pts.length; i += 5) {
        const x = pts[i] + Math.sin(t / 1700 + pts[i + 3]) * 3, y = pts[i + 1] + Math.cos(t / 2100 + pts[i + 3]) * 3;
        const dx = fx - x, dy = fy - y, d = Math.hypot(dx, dy) || 1, near = Math.max(0, 1 - d / R);
        const edge = Math.min(1, y / (H * 0.1)) * Math.min(1, (H - y) / (H * 0.3));
        const a = (0.12 + 0.7 * near * near * near) * edge * (dark ? 1.15 : 1);
        if (a < 0.03) continue;
        const len = (1.5 + 6 * near * near) * pts[i + 4], ux = dx / d * len, uy = dy / d * len;
        const push = near * near * near * 18, ox = -dx / d * push, oy = -dy / d * push;
        fg.globalAlpha = Math.min(a, 0.9); fg.strokeStyle = SPECTRUM[pts[i + 2]];
        fg.beginPath(); fg.moveTo(x + ox - ux, y + oy - uy); fg.lineTo(x + ox + ux, y + oy + uy); fg.stroke();
      }
      fg.globalAlpha = 1;
    };
    host.addEventListener('pointermove', e => { const b = host.getBoundingClientRect(); tx = e.clientX - b.left; ty = e.clientY - b.top; inside = true; if (calm.matches) draw(0); });
    host.addEventListener('pointerleave', () => { inside = false; });
    if ('ResizeObserver' in window) new ResizeObserver(() => { layout(); draw(performance.now()); }).observe(host); else window.addEventListener('resize', layout);
    layout();
    animate(host, draw);
  }

  // Black stage: a lens of particles circling the logo, tilted like rings seen from the side.
  const lens = document.querySelector('.lens canvas'), lg = lens && lens.getContext && lens.getContext('2d');
  if (lg) {
    const box = lens.parentElement, stage = box.closest('.stage');
    let W = 0, H = 0, dpr = 1, ps = [], tilt = 0.34, tiltTo = 0.34, spin = 0, spinTo = 0;
    const layout = () => {
      W = box.clientWidth; H = box.clientHeight; if (!W) return;
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      lens.width = Math.round(W * dpr); lens.height = Math.round(H * dpr);
      ps = []; let seed = 5; const rnd = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
      [0.3, 0.4, 0.5, 0.61, 0.73, 0.86, 1].forEach((r, ring) => {
        const n = Math.round(50 + r * 150);
        for (let i = 0; i < n; i++) ps.push(r, (i / n) * 6.2832 + rnd() * 0.05, (ring % 2 ? 1 : -1) * (0.00006 + 0.00016 * (1 - r)), rnd());
      });
    };
    const draw = (t) => {
      if (!W) return;
      t = t || 0;
      tilt += (tiltTo - tilt) * 0.05; spin += (spinTo - spin) * 0.05;
      lg.setTransform(dpr, 0, 0, dpr, 0, 0); lg.clearRect(0, 0, W, H);
      const cx = W / 2, cy = H / 2, R = Math.min(W * 0.46, H * 1.3);
      for (let i = 0; i < ps.length; i += 4) {
        const r = ps[i], a = ps[i + 1] + t * ps[i + 2] + spin, z = Math.sin(a), depth = (z + 1) / 2;
        const x = cx + Math.cos(a) * r * R, y = cy + z * r * R * tilt;
        const hue = (a * 57.3 + t * 0.012 + r * 90) % 360;
        lg.globalAlpha = (0.12 + 0.8 * depth) * (0.55 + 0.45 * (1 - r)) * (0.7 + 0.3 * ps[i + 3]);
        lg.fillStyle = 'hsl(' + hue + ' 90% 64%)';
        const s = 0.6 + 1.6 * depth;
        lg.fillRect(x - s / 2, y - s / 2, s, s);
      }
      lg.globalAlpha = 1;
    };
    stage.addEventListener('pointermove', e => { const b = stage.getBoundingClientRect(); tiltTo = 0.2 + 0.3 * (e.clientY - b.top) / b.height; spinTo = ((e.clientX - b.left) / b.width - 0.5) * 0.6; });
    stage.addEventListener('pointerleave', () => { tiltTo = 0.34; spinTo = 0; });
    if ('ResizeObserver' in window) new ResizeObserver(() => { layout(); draw(performance.now()); }).observe(box);
    layout();
    animate(box, draw);
    // The app window rises and settles as the stage scrolls into view.
    const shot = stage.querySelector('.showcase');
    if (shot) {
      const rise = () => {
        const b = shot.getBoundingClientRect(), vh = innerHeight;
        const p = calm.matches ? 1 : Math.max(0, Math.min(1, (vh - b.top) / (vh * 0.75)));
        shot.style.setProperty('--p', p.toFixed(3));
      };
      addEventListener('scroll', rise, { passive: true }); addEventListener('resize', rise); rise();
    }
  }

  // Feature chips gliding along an arc; they pause while the pointer is over them.
  const arc = document.querySelector('.chip-arc');
  if (arc) {
    const chips = [...arc.querySelectorAll('li')];
    let off = 0, last = 0, held = false, W = 0;
    const place = (t) => {
      t = t || 0;
      const dt = last ? Math.min(64, t - last) : 0; last = t;
      if (!held && !calm.matches) off += dt * 0.035;
      W = arc.clientWidth;
      const step = W < 640 ? 58 : 70, total = chips.length * step, A = W < 640 ? 34 : 56;
      chips.forEach((c, i) => {
        let x = ((i * step - off) % total + total) % total - step;
        const u = Math.max(0, Math.min(1, (x + step / 2) / W));
        const y = A * (1 - Math.sin(Math.PI * u));
        c.style.transform = 'translate(' + x.toFixed(1) + 'px,' + y.toFixed(1) + 'px)';
        c.style.opacity = x < -step / 2 || x > W ? 0 : 1;
      });
    };
    arc.addEventListener('pointerenter', () => { held = true; });
    arc.addEventListener('pointerleave', () => { held = false; });
    arc.classList.add('live');
    if ('ResizeObserver' in window) new ResizeObserver(() => place(performance.now())).observe(arc);
    animate(arc, place);
  }

  // A statement that lights up word by word as it scrolls through the screen.
  const lit = document.querySelector('[data-lit]');
  if (lit && !calm.matches) {
    const words = [...lit.children];
    lit.classList.add('lit-ready');
    const light = () => {
      const b = lit.getBoundingClientRect(), vh = innerHeight;
      const p = Math.max(0, Math.min(1, (vh * 0.82 - b.top) / (b.height + vh * 0.25)));
      const n = Math.round(p * words.length);
      words.forEach((w, i) => w.classList.toggle('on', i < n));
    };
    addEventListener('scroll', light, { passive: true }); addEventListener('resize', light); light();
  }

  const menus = [...document.querySelectorAll('.dl-menu')];
  // "This device" only when the browser says exactly which chip this is (Chrome and Edge do; Safari does not).
  const ua = navigator.userAgent, os = /Android/.test(ua) ? 'android' : /Mac/.test(navigator.platform || ua) ? 'mac' : /Win/.test(navigator.platform || ua) ? 'win' : '';
  const mark = (id) => menus.forEach(m => m.querySelectorAll('[data-os="' + id + '"]').forEach(a => a.classList.add('here')));
  if (os === 'android') mark('android');
  else if (os && navigator.userAgentData && navigator.userAgentData.getHighEntropyValues)
    navigator.userAgentData.getHighEntropyValues(['architecture']).then(v => { if (v.architecture === 'arm' || v.architecture === 'x86') mark(os + '-' + v.architecture); }).catch(() => {});
  const closeAll = (except) => menus.forEach(m => { if (m === except) return; const b = m.querySelector('button'); b.setAttribute('aria-expanded', 'false'); m.querySelector('.dl-pop').hidden = true; });
  menus.forEach(m => {
    const b = m.querySelector('button'), pop = m.querySelector('.dl-pop'), items = [...pop.querySelectorAll('a')];
    const open = (focusLast) => { closeAll(m); pop.hidden = false; b.setAttribute('aria-expanded', 'true');
      const r = m.getBoundingClientRect(); pop.classList.toggle('right', r.left + 260 > innerWidth - 12);
      (focusLast ? items[items.length - 1] : items[0]).focus(); };
    const close = (back) => { pop.hidden = true; b.setAttribute('aria-expanded', 'false'); if (back) b.focus(); };
    b.addEventListener('click', () => pop.hidden ? open() : close());
    b.addEventListener('keydown', e => { if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); open(e.key === 'ArrowUp'); } });
    pop.addEventListener('keydown', e => {
      const i = items.indexOf(document.activeElement);
      if (e.key === 'ArrowDown') { e.preventDefault(); items[(i + 1) % items.length].focus(); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); items[(i - 1 + items.length) % items.length].focus(); }
      else if (e.key === 'Home') { e.preventDefault(); items[0].focus(); }
      else if (e.key === 'End') { e.preventDefault(); items[items.length - 1].focus(); }
      else if (e.key === 'Escape') { e.preventDefault(); close(true); }
      else if (e.key === 'Tab') close(false);
    });
    items.forEach(a => a.addEventListener('click', () => close(false)));
  });
  document.addEventListener('click', e => { if (!e.target.closest('.dl-menu')) closeAll(); });
})();
</script>`;

function page({ path, title, description, body, schema = [], ogType = "website" }) {
  const url = SITE + (path === "/" ? "/" : path);
  const ld = [
    { "@context": "https://schema.org", "@type": "Organization", name: "OfficeSight", url: SITE, logo: `${SITE}/icon-512.png` },
    ...schema,
  ];
  if (path !== "/") {
    ld.push({
      "@context": "https://schema.org", "@type": "BreadcrumbList",
      itemListElement: [
        { "@type": "ListItem", position: 1, name: "Home", item: SITE + "/" },
        { "@type": "ListItem", position: 2, name: title.split(" | ")[0], item: url },
      ],
    });
  }
  return `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${title}</title>
<meta name="description" content="${description}">
<link rel="canonical" href="${url}">
<meta name="theme-color" content="#fdfdfd" media="(prefers-color-scheme: light)">
<meta name="theme-color" content="#0c0c0e" media="(prefers-color-scheme: dark)">
<script>try { const t = localStorage.getItem('theme'); if (t === 'dark' || t === 'light') document.documentElement.dataset.theme = t; } catch (e) {}</script>
<meta name="color-scheme" content="light dark">
<meta property="og:type" content="${ogType}">
<meta property="og:site_name" content="OfficeSight">
<meta property="og:title" content="${title}">
<meta property="og:description" content="${description}">
<meta property="og:url" content="${url}">
<meta property="og:image" content="${SITE}/og-image.png">
<meta property="og:image:width" content="1200">
<meta property="og:image:height" content="630">
<meta name="twitter:card" content="summary_large_image">
<link rel="icon" href="/favicon.svg" type="image/svg+xml">
<link rel="icon" href="/favicon-64.png" sizes="64x64" type="image/png">
<link rel="apple-touch-icon" href="/apple-touch-icon.png">
<link rel="manifest" href="/site.webmanifest">
<link rel="stylesheet" href="/assets/site.css?v=${CSS_HASH}">
${ld.map((o) => `<script type="application/ld+json">${JSON.stringify(o)}</script>`).join("\n")}
</head>
<body>
${header(path)}
<main id="main">
${body}
</main>
${footer}
${script}
</body>
</html>
`;
}

// ---------- reusable blocks ----------
// Words wrapped one by one, so a statement can light up word by word as it scrolls into view.
const litWords = (text) => text.split(" ").map((w) => `<span>${w}</span>`).join(" ");

// The round feature chips that glide along an arc on the home page (icon, name).
const CHIPS = [["eye", "Live screens"], ["mouse", "Remote control"], ["files", "File transfer"], ["tree", "Network map"], ["shield", "App and website rules"],
  ["chart", "Work reports"], ["camera", "Screenshot history"], ["bell", "Alerts"], ["chat", "Messages and help requests"], ["lock", "Lock screen"],
  ["clock", "Work hours"], ["usb", "USB blocking"], ["wake", "Wake-on-LAN"], ["power", "Restart and shut down"], ["globe", "Other Wi-Fi networks"]];
const chipList = (hidden) => CHIPS.map(([icon, name]) =>
  `<li${hidden ? ' aria-hidden="true"' : ""} title="${name}">${I[icon]}${hidden ? "" : `<span class="sr">${name}</span>`}</li>`).join("");
const mockup = `
<div class="showcase" aria-label="The OfficeSight admin app: a map of the office computers on the left and live screens on the right" role="img">
  <div class="app-window">
    <div class="app-titlebar"><span class="dots"><i></i><i></i><i></i></span><span>OfficeSight Admin</span></div>
    <div class="app-body">
      <div class="app-side" aria-hidden="true">
        <div class="tree-row sel">All computers <span class="n">5/6</span></div>
        <div class="tree-row l1">Windows PCs <span class="n">3/4</span></div>
        <div class="tree-row l2"><span class="dot"></span>RECEPTION-1</div>
        <div class="tree-row l2"><span class="dot away"></span>LAB-DESK</div>
        <div class="tree-row l2"><span class="dot"></span>BILLING</div>
        <div class="tree-row l2"><span class="dot off"></span>STORE-PC</div>
        <div class="tree-row l1">Macs <span class="n">2/2</span></div>
        <div class="tree-row l2"><span class="dot"></span>PARTNER-MACBOOK</div>
        <div class="tree-row l2"><span class="dot"></span>REPORTS-IMAC</div>
        <div class="tree-row">Groups</div>
        <div class="tree-row l1">Front desk <span class="n">2</span></div>
        <div class="tree-row l1">Lab <span class="n">2</span></div>
        <div class="tree-row">Without OfficeSight <span class="n">7</span></div>
      </div>
      <div class="app-main" aria-hidden="true">
        <div class="app-head"><div><strong>Office computers</strong><span>5 of 6 computers online</span></div><div class="app-tools"><i></i><i></i><i></i></div></div>
        <div class="cards">
          <div class="card-pc"><div class="screen"><span class="win" style="left:8%;top:10%;width:58%;height:66%"></span><span class="line" style="left:12%;top:30%;width:40%"></span><span class="line" style="left:12%;top:42%;width:30%"></span><span class="win" style="left:60%;top:24%;width:32%;height:46%"></span><span class="bar"></span></div><div class="pc-meta"><b>RECEPTION-1</b><span class="chip">Working</span></div><div class="pc-sub">Priya · Billing software</div></div>
          <div class="card-pc"><div class="screen mac"><span class="bar"></span><span class="win" style="left:14%;top:16%;width:70%;height:64%"></span><span class="line" style="left:20%;top:36%;width:46%"></span><span class="line" style="left:20%;top:48%;width:34%"></span></div><div class="pc-meta"><b>PARTNER-MACBOOK</b><span class="chip">Working</span></div><div class="pc-sub">Mac · Numbers – Monthly report</div></div>
          <div class="card-pc"><div class="screen"><span class="win" style="left:20%;top:14%;width:60%;height:62%"></span><span class="line" style="left:26%;top:34%;width:44%"></span><span class="bar"></span></div><div class="pc-meta"><b>LAB-DESK</b><span class="chip away">Away 14m</span></div><div class="pc-sub">Ravi · Lab results</div></div>
        </div>
      </div>
    </div>
  </div>
</div>`;

const features = [
  ["eye", "Live screens", "Every computer as a live picture, refreshed every couple of seconds. Open one to watch it full size, as smooth as your network allows."],
  ["mouse", "Remote control", "Take over the mouse and keyboard to fix something or show someone how. Every view and control session is written to the activity log the employee can open."],
  ["files", "Send and collect files", "Drop a file onto a computer, browse its folders, or collect what employees put in their Send to Admin folder."],
  ["tree", "Network map", "A tree of every Windows PC and Mac with OfficeSight, your own groups, and every other device on the network, phones and printers included."],
  ["shield", "Rules that stick", "Block apps, websites and USB drives. Rules keep working when your app is closed and can apply only in work hours."],
  ["chart", "Daily work reports", "Working and idle time, the first and last minute of the day, top apps and top websites, for each computer."],
  ["camera", "Screenshot history", "A small screenshot every few minutes, kept as many days as you choose, so you can see how the day went."],
  ["bell", "Alerts", "Know when someone opens a blocked app, plugs in a USB drive, or OfficeSight is stopped on a Mac."],
  ["chat", "Messages and help requests", "Message one person or everyone. Employees can message you or ask for help from the OfficeSight icon."],
  ["lock", "Lock screens", "Lock one screen or every screen with one click, for breaks, meetings or end of day. Work stays open underneath."],
  ["wake", "Wake, restart, shut down", "Switch computers on over the network, restart them, shut them down or sign people out at the end of the day."],
  ["laptop", "Windows, Mac and Android", "Same features on computers. Watch Macs from a Windows PC, the whole office from your MacBook, and the office phones too."],
  ["clock", "Attendance and salary sheet", "A monthly sheet with present, late, half day and absent, paid days and pay, built from when each PC was used. Export it for Excel."],
  ["power", "PC health and fix tools", "See which PCs have a full disk, antivirus off or a waiting restart, then end stuck apps, restart services or run a command without taking over the screen."],
  ["eye", "Fair and private", "Employees see exactly what is recorded, their own hours and every admin action. Meetings count as work, and banking or chosen apps are blurred."],
];

const featureTiles = (list) => list.map(([icon, title, text]) => `
      <article class="tile reveal"><div class="icon">${I[icon]}</div><h3>${title}</h3><p>${text}</p></article>`).join("");

const downloadButtons = () => `
      <div class="ctas">
        ${platformMenu(`${I.download}Download free`, "btn btn-primary")}
        <a class="btn btn-tonal" href="/setup">How to set up</a>
      </div>`;

const faqs = [
  ["Is OfficeSight free?", "Yes. There is no subscription, no account and no limit on the number of computers."],
  ["Does it work on Mac?", "Yes. Both apps run on Windows 10 and 11 and on macOS 13 Ventura or newer, on Apple silicon and Intel. A Windows admin can watch Macs and a Mac admin can watch Windows PCs."],
  ["Our office has several Wi-Fi networks from different internet companies. Can one admin see them all?", "Yes. Connect the admin computer to every network at the same time (a network cable, its own Wi-Fi and a USB Wi-Fi adapter, for example) and make sure the routers use different addresses. Computers from every network then appear in the one admin app. See Several Wi-Fi networks in the setup guide."],
  ["Can I see and control the office computers while I travel?", "Yes, two ways, without our servers. Easiest: leave the office admin computer on and reach it with a free remote desktop app such as Chrome Remote Desktop. Or join your laptop to the office through your own VPN (Tailscale or ZeroTier, for example) and type the office network in Settings → Use from outside the office. See Use from outside the office in the setup guide."],
  ["Can it make our attendance and salary sheet?", "Yes, on Windows (version 1.4). Attendance shows present, late, half day and absent for each day of the month from when each PC was used, with paid days and pay from each employee's monthly salary. You set the office start time, grace minutes, half day, weekly off, holidays and late-mark rule, fix any day, and export the month for Excel."],
  ["Does it work on Android phones?", "Yes, on office phones with Android 8 or newer. You can view the screen, help by tapping and typing, send and collect files, send messages, lock the screen, block apps and websites and see a work report. Android asks the employee to allow screen viewing after every restart, and phones can't be restarted or shut down remotely. The admin app runs on Android too."],
  ["Do the computers need the internet?", "No. OfficeSight works on your office network (Wi-Fi or cable). Screens, files and reports go straight from each computer to the admin app and never through the internet or any cloud server."],
  ["Will employees know?", "Yes, and they should. A small OfficeSight icon is always visible, and every time you view or control a screen is written to the activity log the employee can open from that icon (\u201cWhat my administrator did\u201d). Your dashboard shows a small, low-detail preview of each screen. You must tell employees in writing before you install it; the setup guide includes a short notice you can use."],
  ["Does it record keystrokes or passwords?", "No. OfficeSight never logs keystrokes, never captures passwords and has no hidden mode."],
  ["Can an employee turn it off?", "Not without the office password and an administrator account. On Windows it runs as a protected service. On a Mac, if it is stopped, it starts again and you get an alert."],
  ["Our office has several Wi-Fi networks. Does it work?", "Yes. Computers on the same Wi-Fi as the admin app appear by themselves. A computer on another Wi-Fi (another router) connects to the admin app instead: put the admin computer on the main Wi-Fi, then type its address once on that computer under Other Wi-Fi. The admin app groups computers by network, and you can name each one. The setup guide shows each step."],
  ["How many computers can I watch?", "As many as are on your network. Thumbnails only refresh while you are looking at them, so the app stays light on every computer."],
  ["How heavy is it on the employee's computer?", "Very light. When nobody is watching it uses almost no processor time and a few megabytes of memory. It only captures the screen when you look at it."],
  ["Is the connection secure?", "Yes. Everything between the apps is encrypted (AES-256) and signed (HMAC-SHA256) with a key made from your office password. Without the password nobody can see or control anything."],
  ["Why does my Mac say it can't check the app?", "The Mac apps are not signed by Apple yet. The first time, double-click the app and click Done, then go to System Settings → Privacy & Security, click Open Anyway and type your Mac password. You do this once per app on each Mac. Signed versions that open normally are on the way."],
];

const faqHtml = (list) => `<div class="faq">${list.map(([q, a]) => `
  <details><summary>${q}</summary><div><p>${a}</p></div></details>`).join("")}
</div>`;

const faqSchema = (list) => ({
  "@context": "https://schema.org", "@type": "FAQPage",
  mainEntity: list.map(([q, a]) => ({ "@type": "Question", name: q, acceptedAnswer: { "@type": "Answer", text: a } })),
});

const appSchema = {
  "@context": "https://schema.org", "@type": "SoftwareApplication", name: "OfficeSight",
  applicationCategory: "BusinessApplication", operatingSystem: "Windows 10, Windows 11, macOS 13 or later, Android 8 or later",
  softwareVersion: VERSION, datePublished: RELEASED, url: SITE, downloadUrl: `${SITE}/download`, image: `${SITE}/icon-512.png`,
  description: "Free office computer monitoring and remote desktop for Windows PCs and Macs on your own network: live screens, remote control, file transfer, rules, reports and a network map.",
  offers: { "@type": "Offer", price: "0", priceCurrency: "USD" },
  featureList: features.map(([, t]) => t).join(", "),
};

const dlCard = (os, role, file, bullets, recommended) => {
  const osIcon = os === "Windows" ? I.windows : os === "Android" ? I.android : I.apple;
  const req = os === "Windows" ? "Windows 10 or 11 · x64 and ARM" : os === "Android" ? "Android 8 or newer · phones and tablets" : "macOS 13 Ventura or newer · Apple silicon and Intel";
  const btn = file
    ? `<a class="btn ${recommended ? "btn-primary" : "btn-tonal"}" href="${file.href}" download>${I.download}Download ${role === "Admin" ? "admin app" : "employee app"} for ${os}</a>
        <span class="meta">Version ${file.version} · ${os === "Android" ? "APK" : "ZIP"} · ${file.size} · ${req}</span>`
    : `<span class="btn btn-tonal" aria-disabled="true">${I.download}Being prepared</span>
        <span class="meta">The ${os} ${role === "Admin" ? "admin" : "employee"} app for version ${VERSION} is on its way. ${req}.</span>`;
  return `
      <article class="dl-card${recommended ? " recommended" : ""}">
        <span class="os">${osIcon}${os}</span>
        <h3>${role === "Admin" ? "OfficeSight Admin" : "OfficeSight for employees"}</h3>
        <ul>${bullets.map((b) => `<li>${b}</li>`).join("")}</ul>
        ${btn}
      </article>`;
};

// ---------- pages ----------
const pages = [];

pages.push({
  path: "/", file: "index.html", priority: "1.0",
  title: "OfficeSight – Monitor and Control Office Computers and Phones, Windows, Mac and Android",
  description: "Free employee computer monitoring for your office network. Live screens, remote control, file transfer, app and website rules, work reports and a map of every Windows PC and Mac.",
  schema: [appSchema, faqSchema(faqs.slice(0, 6))],
  body: `
<section class="hero hero-x">
  <canvas class="field" aria-hidden="true"></canvas>
  <div class="wrap">
    <a class="pill" href="/features#windows-and-mac"><b>Free</b> Windows, Mac and Android, version ${VERSION} <span class="go">→</span></a>
    <h1 data-type><span>Every office computer.</span> <span class="soft">In one view.</span></h1>
    <p class="lead">See every screen live, take control to help, send files, and set rules that keep work on track. On Windows, Mac and Android phones, over your own office network, for free.</p>
    ${downloadButtons()}
    <p class="cta-note">No account. No cloud. Install in about two minutes per computer.</p>
  </div>
</section>

<section class="stage">
  <div class="wrap">
    <div class="lens" aria-hidden="true"><canvas></canvas><span class="lens-glow"></span><span class="lens-mark">${LOGO}</span></div>
    <h2 class="stage-line">See it. Help with it. <span class="soft">From your own desk.</span></h2>
    ${mockup}
  </div>
</section>

<section class="story">
  <div class="chip-arc">
    <ul aria-label="What OfficeSight does">${chipList(false)}${chipList(true)}</ul>
  </div>
  <div class="wrap">
    <p class="statement" data-lit>${litWords("OfficeSight looks after every computer in your office from one calm screen: watch work live, step in to help, move files and keep work hours for work. All on your own network, with nothing hidden from the people you look after.")}</p>
  </div>
</section>

<section class="band tight">
  <div class="wrap stats">
    <div><h3>Windows + Mac</h3><p>Both directions</p></div>
    <div><h3>AES-256</h3><p>Encrypted end to end</p></div>
    <div><h3>0 cloud</h3><p>Stays on your network</p></div>
    <div><h3>Always visible</h3><p>Employees can see it</p></div>
  </div>
</section>

<section>
  <div class="wrap">
    <div class="section-head">
      <span class="eyebrow">Everything you need</span>
      <h2>Look after the whole office. <span class="soft">Without leaving your desk.</span></h2>
      <p class="lead">The tools IT teams use in big companies, made simple enough for a clinic, a shop or a small office.</p>
    </div>
    <div class="grid grid-3">${featureTiles(features.slice(0, 6))}
    </div>
    <p class="more"><a href="/features">See all features</a></p>
  </div>
</section>

<section class="band">
  <div class="wrap split">
    <div>
      <span class="eyebrow">Network map</span>
      <h2>Know what is on your network. <span class="soft">Every device.</span></h2>
      <p class="lead">The sidebar lists every Windows PC and Mac running OfficeSight, groups you create like Reception or Lab, and every other device it finds: phones, printers, routers and computers that still need the app.</p>
      <ul class="checks">
        <li>${I.check}<span>Green, amber and grey dots show who is working, away or off.</span></li>
        <li>${I.check}<span>Computers that are off stay on the list. Wake them up over the network.</span></li>
        <li>${I.check}<span>Spot a computer without OfficeSight and send its user the download link.</span></li>
      </ul>
    </div>
    <div class="tile big glow-card" aria-hidden="true">
      <div class="tree-row sel">All computers <span class="n">5/6</span></div>
      <div class="tree-row l1">Windows PCs <span class="n">3/4</span></div>
      <div class="tree-row l2"><span class="dot"></span>RECEPTION-1</div>
      <div class="tree-row l2"><span class="dot off"></span>STORE-PC</div>
      <div class="tree-row l1">Macs <span class="n">2/2</span></div>
      <div class="tree-row l2"><span class="dot"></span>PARTNER-MACBOOK</div>
      <div class="tree-row">Without OfficeSight <span class="n">7</span></div>
      <div class="tree-row l1">Android phone · 192.168.0.9</div>
      <div class="tree-row l1">Printer · 192.168.0.40</div>
      <div class="tree-row l1">Windows PC · 192.168.0.23</div>
    </div>
  </div>
</section>

<section>
  <div class="wrap">
    <div class="section-head center">
      <span class="eyebrow">How it works</span>
      <h2>Set up in three steps. <span class="soft">About two minutes each.</span></h2>
    </div>
    <div class="grid grid-3 steps">
      <div class="step reveal"><h3>Install the admin app</h3><p class="muted">On your own computer, Windows or Mac. Create an office password.</p></div>
      <div class="step reveal"><h3>Install the employee app</h3><p class="muted">On each office computer, type the same office password. It starts by itself after every restart.</p></div>
      <div class="step reveal"><h3>Open the admin app</h3><p class="muted">Every computer appears on its own. Watch, help, send files and set rules.</p></div>
    </div>
    <p class="more"><a href="/setup">Read the full setup guide</a></p>
  </div>
</section>

<section class="band">
  <div class="wrap split">
    <div>
      <span class="eyebrow">Open by design</span>
      <h2>Monitoring your team can trust. <span class="soft">Nothing hidden.</span></h2>
      <p class="lead">OfficeSight is built for fair, open supervision of company computers, not for spying.</p>
      <ul class="checks">
        <li>${I.check}<span>The OfficeSight icon is always visible on every computer.</span></li>
        <li>${I.check}<span>The employee can open their own activity log from the OfficeSight icon and see every time a screen was viewed or controlled.</span></li>
        <li>${I.check}<span>No keystroke logging, no passwords, no hidden mode. Ever.</span></li>
        <li>${I.check}<span>Encrypted with your office password. Nothing leaves your network.</span></li>
      </ul>
      <p style="margin-top:24px"><a href="/security">How OfficeSight protects your data</a></p>
    </div>
    <div class="notice glow-card">${I.info}<div><strong>Tell your employees first.</strong><p style="margin:6px 0 0">Many countries require it, and it builds trust. The setup guide has a short written notice you can hand out or put up.</p></div></div>
  </div>
</section>

<section>
  <div class="wrap">
    <div class="section-head"><span class="eyebrow">Questions</span><h2>Good to know. <span class="soft">Before you start.</span></h2></div>
    ${faqHtml(faqs.slice(0, 6))}
    <p class="more"><a href="/faq">More answers</a></p>
  </div>
</section>

<section class="final-wrap">
  <div>
    <div class="final">
      <h2>Start with one computer today. <span class="soft">Add the rest tomorrow.</span></h2>
      <p>Free for every computer in your office. Takes a couple of minutes.</p>
      ${downloadButtons()}
    </div>
  </div>
</section>`,
});

pages.push({
  path: "/features", file: "features/index.html", priority: "0.9",
  title: "Features: Live Screens, Remote Control, Rules and Reports | OfficeSight",
  description: "Everything OfficeSight does on Windows, Mac and Android: live screens, remote control, file transfer, network map, app, website and USB rules, work hours, reports, screenshot history, alerts and Wake-on-LAN.",
  schema: [appSchema],
  body: `
<section class="page-hero hero">
  <div class="wrap">
    <span class="eyebrow">Features</span>
    <h1>Everything you need. <span class="soft">To run the office.</span></h1>
    <p class="lead">One admin app for every computer, with the same features on Windows and Mac.</p>
    ${downloadButtons()}
  </div>
</section>
<section>
  <div class="wrap grid grid-3">${featureTiles(features)}
  </div>
</section>
<section id="office-tools">
  <div class="wrap">
    <div class="section-head"><span class="eyebrow">New in 1.4 · Windows</span><h2>Attendance, health and fixes. <span class="soft">Without a cloud.</span></h2><p class="lead">The things small offices asked for most, built into the free admin app.</p></div>
    <div class="grid grid-3">
      <article class="tile reveal" id="attendance"><div class="icon">${I.clock}</div><h3>Attendance and salary</h3><p>Open <b>Attendance</b> for a month sheet: P present, L late, H half day, A absent, W weekly off and holidays, with paid days and pay from each employee's monthly salary. Set the start time, grace minutes, half day, weekly off and how many late marks cut half a day. Fix any day, or approve the employee's own request to fix their time. Export for Excel.</p></article>
      <article class="tile reveal" id="health"><div class="icon">${I.power}</div><h3>PC health and fix tools</h3><p><b>Health</b> lists every PC's disk, antivirus, firewall, restart and memory, plus model and Windows version as an inventory. PCs warn you by themselves. Right-click a PC → <b>Fix in the background</b> to end a stuck app, restart the print spooler, see installed apps or run a command, while the employee keeps working. <b>Why is it offline?</b> explains in plain words what's wrong.</p></article>
      <article class="tile reveal" id="trust"><div class="icon">${I.eye}</div><h3>Fair and private</h3><p>Each employee reads a plain notice of what is recorded and confirms it, and you see when. From the OfficeSight icon they can open <b>My day</b> and <b>What my administrator did</b>. After time away from the PC they can say meeting, phone call or other work, so it counts as working time. Banking, password and chosen apps are blurred in screenshots.</p></article>
    </div>
  </div>
</section>
<section class="band" id="rules">
  <div class="wrap split">
    <div>
      <span class="eyebrow">Rules</span>
      <h2>Keep work time for work. <span class="soft">Breaks stay free.</span></h2>
      <p class="lead">Set the rules once. Every computer keeps them, even when the admin app is closed or the computer was off when you saved them.</p>
      <ul class="checks">
        <li>${I.check}<span><b>Block apps</b> such as games or chat. They close as soon as they open, and you get an alert.</span></li>
        <li>${I.check}<span><b>Block websites</b> in every browser, with quick sets for social media, video and shopping.</span></li>
        <li>${I.check}<span><b>Block USB drives</b> so patient or customer data can't be copied out. Phones still charge.</span></li>
        <li>${I.check}<span><b>Work hours</b>: apply app and website blocks only on chosen days and times, so breaks stay free.</span></li>
      </ul>
    </div>
    <div class="tile big"><div class="icon">${I.clock}</div><h3>Example</h3><p>Block YouTube and games Monday to Saturday from 09:00 to 18:00. Lunch break and evenings stay free. Night shifts like 22:00 to 06:00 work too.</p></div>
  </div>
</section>
<section id="windows-and-mac">
  <div class="wrap">
    <div class="section-head"><span class="eyebrow">Windows and Mac</span><h2>Same features. <span class="soft">Both ways.</span></h2><p class="lead">Mix Windows PCs and Macs freely. The admin app on either system sees and controls both.</p></div>
    <table class="compare">
      <thead><tr><th>Feature</th><th>Windows</th><th>Mac</th></tr></thead>
      <tbody>
        <tr><td>Live screen and full-size viewer</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Remote mouse and keyboard</td><td class="yes">Yes</td><td class="yes">Yes, after the employee allows Accessibility</td></tr>
        <tr><td>Send, browse and collect files</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Block apps, websites, USB drives, work hours</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Reports and screenshot history</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Messages, help requests, lock screen</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Restart, shut down, sign out, Wake-on-LAN</td><td class="yes">Yes</td><td class="yes">Yes</td></tr>
        <tr><td>Starts by itself after a restart</td><td class="yes">Yes, as a protected service</td><td class="yes">Yes, as a system service</td></tr>
        <tr><td>Attendance sheet, PC health, fix tools, employee notice (1.4)</td><td class="yes">Yes</td><td>Coming next</td></tr>
        <tr><td>Admin app</td><td class="yes">Windows 10 and 11</td><td class="yes">macOS 13 or newer</td></tr>
      </tbody>
    </table>
    <p class="muted" style="margin-top:16px">On a Mac, the screen is shared only after the employee allows Screen Recording in System Settings, as macOS requires. The setup window walks them through it.</p>
    <h3 id="android" style="margin-top:40px">Android phones</h3>
    <p>Office phones you give employees appear in the same list, under Android phones. You get the live screen, touch control (tap, swipe, type, Back and Home), files, messages, lock screen, app and website rules, the work report and screenshot history. Android shows its own screen-sharing sign and asks the employee to allow viewing after every restart; restart, shut down and Wake-on-LAN are not available on phones. The admin app is also available for Android.</p>
  </div>
</section>
<section class="band" id="light">
  <div class="wrap split">
    <div>
      <span class="eyebrow">Light on every computer</span>
      <h2>Built to stay out of the way. <span class="soft">Light on every computer.</span></h2>
      <p class="lead">The employee app only captures the screen while you are looking at it. When nobody watches, it uses almost no processor time and a few megabytes of memory.</p>
    </div>
    <ul class="checks">
      <li>${I.check}<span>Thumbnails refresh only while they are on your screen.</span></li>
      <li>${I.check}<span>Unchanged screens are not sent again.</span></li>
      <li>${I.check}<span>Small downloads, no extra software to install.</span></li>
    </ul>
  </div>
</section>`,
});

pages.push({
  path: "/download", file: "download/index.html", priority: "0.9",
  title: "Download OfficeSight for Windows, Mac and Android (Free)",
  description: `Download OfficeSight ${VERSION}: the admin app and the employee app for Windows 10, Windows 11, macOS 13 or newer and Android 8 or newer. Free, no account needed.`,
  schema: [appSchema],
  body: `
<section class="page-hero hero">
  <div class="wrap">
    <span class="eyebrow">Download</span>
    <h1>Get OfficeSight. <span class="soft">Version ${VERSION}, free.</span></h1>
    <p class="lead">Two apps: the <b>admin app</b> for you, and the <b>employee app</b> for every office computer and phone. Use the same office password on all of them.</p>
  </div>
</section>
<section style="padding-top:24px" id="windows">
  <div class="wrap">
    <h2>Windows</h2>
    <p class="plat-note">${I.windows}One download for Windows 10 and 11, on Intel and AMD (x64) and on ARM computers.</p>
    <div class="grid grid-2">
      ${dlCard("Windows", "Admin", files.adminWin, ["For your own computer", "See every screen, control, send files, set rules", "Starts with Windows if you like"], true)}
      ${dlCard("Windows", "Employee", files.employeeWin, ["For each office computer", "Runs as a protected service, starts after every restart", "Always shows its icon and notices"], false)}
    </div>
  </div>
</section>
<section id="mac" class="band">
  <div class="wrap">
    <h2>Mac</h2>
    <p class="plat-note">${I.apple}One download for every Mac from macOS 13 Ventura: Apple silicon (M1 and newer) and Intel.</p>
    <div class="grid grid-2">
      ${dlCard("Mac", "Admin", files.adminMac, ["For your MacBook or iMac", "Same features as the Windows admin", "Sees Windows PCs and Macs"], true)}
      ${dlCard("Mac", "Employee", files.employeeMac, ["For each office Mac", "Starts by itself, comes back if stopped", "Asks for Screen Recording and Accessibility once"], false)}
    </div>
    <div class="notice warn" style="margin-top:24px">${I.info}<div><strong>First time opening on a Mac</strong><p style="margin:6px 0 0">The Mac apps are not signed by Apple yet, so macOS stops them once. Double-click the app and click <b>Done</b> (not Move to Bin). Then open System Settings → <b>Privacy &amp; Security</b>, scroll to Security, click <b>Open Anyway</b> and type your Mac password. Once per app, on each Mac. <a href="/setup#mac">Step by step</a></p></div></div>
  </div>
</section>
<section id="android">
  <div class="wrap">
    <h2>Android</h2>
    <p class="plat-note">${I.android}For the office phones you give employees: Android 8 or newer, any brand. The admin app also runs on your own Android phone.</p>
    <div class="grid grid-2">
      ${dlCard("Android", "Employee", files.employeeAndroid, ["For each office phone", "Screen viewing, help by tapping and typing, files, messages, lock", "Always shows the “OfficeSight is on” notification"], true)}
      ${dlCard("Android", "Admin", files.adminAndroid, ["For your own phone", "See and control computers and phones on the office Wi-Fi", "Help requests arrive as notifications"], false)}
    </div>
    <div class="notice warn" style="margin-top:24px">${I.info}<div><strong>Installing on a phone</strong><p style="margin:6px 0 0">The apps come from this site, not Google Play. Open the downloaded file and allow <b>Install unknown apps</b> for your browser when Android asks. If Play Protect warns, tap <b>More details → Install anyway</b>. On Android 13 or newer, turning on <b>Help and app rules</b> needs one extra tap: App info → ⋮ → <b>Allow restricted settings</b>. <a href="/setup#android">Step by step</a></p></div></div>
    <div class="notice" style="margin-top:12px">${I.info}<div><strong>Phone already has the employee app from before 17 December 2026?</strong><p style="margin:6px 0 0">The new version can't update over it. On that phone open Settings → Apps → OfficeSight → <b>Uninstall</b> → <b>Deactivate &amp; uninstall</b>, then install the new file and set it up again with the office password.</p></div></div>
  </div>
</section>
<section>
  <div class="wrap split">
    <div>
      <h2>Before you install</h2>
      <ul class="checks">
        <li>${I.check}<span>All computers on your office network (Wi-Fi or cable). Several Wi-Fi networks work too; see the setup guide.</span></li>
        <li>${I.check}<span>An administrator account on each computer, to install.</span></li>
        <li>${I.check}<span>Your employees told in writing that their work computers are monitored.</span></li>
      </ul>
      <p style="margin-top:24px"><a class="btn btn-tonal" href="/setup">Open the setup guide</a></p>
    </div>
    <div class="tile big"><h3>Checking your download</h3><p>Each ZIP contains the app and a “HOW TO SET UP” text file. The Android apps are single APK files. Your browser or antivirus may ask before opening a new app; choose Keep or Run anyway only for files downloaded from this site.</p></div>
  </div>
</section>`,
});

pages.push({
  path: "/setup", file: "setup/index.html", priority: "0.8",
  title: "Setup Guide: Install OfficeSight on Windows, Mac and Android | OfficeSight",
  description: "Step-by-step guide to install the OfficeSight admin and employee apps on Windows and Mac, allow Mac permissions, tell employees, and fix common problems.",
  schema: [{
    "@context": "https://schema.org", "@type": "HowTo", name: "Set up OfficeSight in an office",
    step: [
      { "@type": "HowToStep", name: "Install the admin app", text: "Download the admin app for Windows or Mac, open it and create an office password." },
      { "@type": "HowToStep", name: "Tell your employees", text: "Give employees a written notice that their work computers are monitored and what you can see." },
      { "@type": "HowToStep", name: "Install the employee app", text: "On each office computer, open the employee app, type the office password and click Install." },
      { "@type": "HowToStep", name: "On Macs, allow two permissions", text: "Allow Screen Recording and Accessibility for OfficeSight Agent in System Settings." },
      { "@type": "HowToStep", name: "Open the admin app", text: "Computers appear on their own within a few seconds." },
    ],
  }],
  body: `
<section class="page-hero">
  <div class="wrap doc">
    <span class="eyebrow">Setup guide</span>
    <h1>Set up OfficeSight. <span class="soft">Step by step.</span></h1>
    <p class="lead">About two minutes per computer. You need an administrator account on each computer. Several Wi-Fi networks work too.</p>
    <nav class="toc" aria-label="On this page"><a href="#admin">1. Admin app</a><a href="#employees">2. Tell employees</a><a href="#windows">3. Windows computers</a><a href="#mac">4. Macs</a><a href="#android">5. Android phones</a><a href="#wifi">6. Several Wi-Fi networks</a><a href="#use">7. Daily use</a><a href="#troubleshooting">Troubleshooting</a><a href="#uninstall">Uninstall</a></nav>
  </div>
</section>
<section style="padding-top:16px">
  <div class="wrap doc">
    <h2 id="admin">1. Install the admin app on your computer</h2>
    <ol>
      <li><a href="/download">Download</a> the admin app for your system and unzip it.</li>
      <li><b>Windows:</b> open <code>OfficeSightAdmin.exe</code>. <b>Mac:</b> drag <b>OfficeSight Admin</b> to Applications and open it. The first time, allow it in System Settings → Privacy &amp; Security → <b>Open Anyway</b> (see step 4).</li>
      <li>Create the <b>office password</b>. Use at least 12 characters (a short sentence works well) and keep it secret: anyone with it can see the computers.</li>
      <li>If Windows asks about network access, allow <b>Private networks</b>. On a Mac, allow <b>Local Network</b> access.</li>
    </ol>

    <h2 id="employees">2. Tell your employees</h2>
    <p>Before installing, tell everyone in writing. You can use this notice:</p>
    <div class="notice"><div><p style="margin:0"><i>“Company computers are monitored with OfficeSight to support work, security and data protection. The administrator always sees a small preview of your screen, can view it live at full size, take control to help, send and receive files, see which apps and websites are used and how long the computer is in use, and keep small screenshots for a few days. Every time your screen is viewed or controlled is written to an activity log you can open from the OfficeSight icon. OfficeSight does not record keystrokes or passwords. Please keep personal activities off company computers.”</i></p></div></div>

    <h2 id="windows">3. Install on each Windows computer</h2>
    <ol>
      <li>Copy <code>OfficeSightAgent.exe</code> to the computer (USB drive, shared folder or download).</li>
      <li>Open it and click <b>Yes</b> when Windows asks for permission.</li>
      <li>Type the office password and click <b>Install</b>. Done: it starts by itself after every restart and the employee can't close it without the office password.</li>
    </ol>

    <h2 id="mac">4. Install on each Mac</h2>
    <ol>
      <li><a href="/download#mac">Download</a> the employee app for Mac, unzip it and drag <b>OfficeSight Agent</b> to Applications.</li>
      <li>Double-click it. macOS says it can't check the app, because it isn't signed by Apple yet: click <b>Done</b> (not Move to Bin).</li>
      <li>Open System Settings → <b>Privacy &amp; Security</b>, scroll down to Security and click <b>Open Anyway</b> next to OfficeSight Agent. Click <b>Open Anyway</b> again and type the Mac's password. Needed once per Mac.</li>
      <li>Type the office password and click <b>Install</b>. Type the Mac's administrator password when asked.</li>
      <li>In the checklist, click <b>Open Screen Recording settings</b> and turn on <b>OfficeSight Agent</b>. Do the same for <b>Accessibility</b> (needed for remote control).</li>
      <li>If macOS asks whether OfficeSight Agent may access the Desktop folder, click <b>Allow</b> (needed for sending and collecting files).</li>
    </ol>
    <p class="muted">A Mac only shares its screen while someone is signed in. At the login window it shows as “At the Mac login window”.</p>

    <h2 id="android">5. Install on each Android phone</h2>
    <ol>
      <li>On the phone, open this site and <a href="/download#android">download</a> the employee app for Android. Open the downloaded file. If Android asks, allow <b>Install unknown apps</b> for the browser, then tap <b>Install</b>. If Play Protect warns, tap <b>More details → Install anyway</b>.</li>
      <li>Open <b>OfficeSight</b>. Read what the office can see, type the employee's name, a name for the phone and the office password, tick the box and tap <b>Start OfficeSight</b>.</li>
      <li>The app then walks through 7 steps, one screen each:
        <ul>
          <li><b>Notices, screen viewing, keep running and lock protection</b>: Android asks with its own pop-up. Tap <b>Allow</b> (for screen viewing <b>Start now</b>, for lock protection <b>Activate</b>). Android asks for screen viewing again after every restart: the phone shows a notification to tap.</li>
          <li><b>Files, work report and help</b>: Android only has a switch in Settings for these. Tap <b>Turn on</b>; the app shows which switch, opens the right page and comes back by itself once it is on.</li>
          <li>On Android 13 or newer, help needs one extra step first: the app opens App info, where you tap ⋮ (top right) → <b>Allow restricted settings</b>.</li>
        </ul>
        Skipped a step? Tap <b>Finish setup</b> on the app's home screen.
      </li>
      <li>The phone appears in the admin app under <b>Android phones</b> within a few seconds, when it is on the office Wi-Fi.</li>
    </ol>
    <p class="muted">Android allows less than a computer: phones can't be restarted or shut down from the admin app, and screen viewing needs the employee's tap after each restart. The employee can uninstall the app; Lock protection makes Android ask first and the admin app gets an alert when it is turned off. Files the office sends are in Download → OfficeSight → From Admin; to send a file to the office, use <b>Share → Send to my office</b>.</p>

    <h2 id="wifi">6. Several Wi-Fi networks (more than one router)</h2>
    <p>Computers on the same Wi-Fi as the admin app appear by themselves. For more than one Wi-Fi, first check how the routers are connected:</p>
    <ul>
      <li><b>One internet connection, extra routers plugged into the main router</b>: follow <a href="#wifi-extra">Extra routers</a> below.</li>
      <li><b>Separate internet connections</b>, each Wi-Fi with its own plan, often from different companies: follow <a href="#wifi-separate">Separate internet connections</a>.</li>
    </ul>

    <h3 id="wifi-extra">Extra routers on one internet connection</h3>
    <p>A computer on a different Wi-Fi can't be reached from the admin computer, so it connects to the admin computer instead. Set it up once:</p>
    <ol>
      <li>Put the admin computer on the <b>main Wi-Fi</b>: the one from the router the internet comes into. Computers on the other routers can reach that one.</li>
      <li>In the admin app open <b>Settings → Computers on other Wi-Fi</b> (Mac: <b>Computers → Computers on Other Wi-Fi</b>). It shows the admin computer's address, for example <code>192.168.29.50</code>. If the firewall asks, click <b>Allow</b>.</li>
      <li>On each computer on another Wi-Fi, open the employee app, choose <b>Other Wi-Fi</b>, type that address and click <b>Save</b>. It appears in the admin app within a minute.</li>
      <li>The sidebar gets a <b>Networks</b> section with one entry per Wi-Fi. Right-click a network to name it, like Lab Wi-Fi.</li>
    </ol>
    <p class="muted">Tip: reserve the admin computer's address in the main router so it never changes. Easiest of all: set the extra routers to Access point mode. Then every Wi-Fi is one network and nothing needs typing.</p>

    <h3 id="wifi-separate">Separate internet connections (for example three Wi-Fi networks from three companies)</h3>
    <p>These networks are not connected to each other, so a computer on one can't reach a computer on another. Instead, connect the <b>admin computer to every network at the same time</b>. The admin app looks for computers on every network the admin computer is on.</p>
    <ol>
      <li>Connect the admin computer (Windows or Mac) to each network: one by <b>network cable</b>, one by its <b>built-in Wi-Fi</b>, and one by a <b>USB Wi-Fi adapter</b> (or a USB network adapter and cable). A computer can stay connected to all of them at once.</li>
      <li>Check that every router uses <b>different addresses</b>. Look at each router's address, for example <code>192.168.1.1</code>, <code>192.168.0.1</code>, <code>192.168.29.1</code>. If two are the same, open one router's settings page and change its LAN address, for example to <code>192.168.10.1</code>. Routers from the same internet company often start with the same address.</li>
      <li>When Windows asks about a new network, choose <b>Private</b>.</li>
      <li>Open the admin app. Computers from every network appear within a few seconds, and View screen and Control work as usual. The sidebar shows each network separately: right-click one to name it, like <b>Accounts Wi-Fi</b>.</li>
    </ol>
    <p class="muted">Nothing changes on the employees' computers, everyone keeps their own internet, and the networks stay separate: the admin computer doesn't join them together. A phone can only be on one Wi-Fi at a time, so the Android admin app sees one network; use a Windows PC or Mac as the admin computer here. Try it with one computer from each network before setting up the whole office.</p>

    <h3 id="away">Use OfficeSight from outside the office (travel, home)</h3>
    <p>OfficeSight has no cloud server, so it does not open your office to the internet by itself. Choose one of these:</p>
    <ol>
      <li><b>Easiest: reach the office admin computer.</b> Leave it on with <b>Settings → Start with Windows</b> turned on (it is by default), install a free remote desktop app such as Chrome Remote Desktop on it, and open it from your phone or laptop wherever you are. You then use the admin app exactly as in the office.</li>
      <li><b>The admin app on your laptop, through your own private network.</b> Install a private network (VPN) app such as Tailscale or ZeroTier on one office computer that is always on, and turn on its option to share the office network (Tailscale calls it a <i>subnet router</i>). Install the same app on your laptop and sign in to the same account. Then in the admin app on the laptop open <b>Settings → Use from outside the office</b> and type the office network, for example <code>192.168.1.0/24</code>. Office computers appear within a minute; you can also use <b>Add PC</b> with an office computer's address.</li>
    </ol>
    <p class="muted">With the second way everything travels encrypted between your own devices; the VPN company sees only that they talk, not the screens. Use a strong office password, and never forward port 47810 on the router to the internet.</p>

    <h2 id="use">7. Daily use</h2>
    <ul>
      <li><b>View screen</b> opens a large live view; <b>Control</b> lets you use the mouse and keyboard.</li>
      <li>Right-click a computer (or use its <b>…</b> button) for files, messages, details, websites, lock, restart, wake-up and groups.</li>
      <li><b>Everyone</b> sends a message, locks or unlocks every screen, or wakes up computers that are off.</li>
      <li><b>Rules</b> blocks apps, websites and USB drives, optionally only in work hours. It also turns on the “what were you doing?” question for fair idle time and lists apps to blur.</li>
      <li><b>Attendance</b> shows the month sheet and pay; <b>Rules</b> in that window sets the start time, half day, weekly off and holidays. Double-click an employee to fix a day or set their monthly salary.</li>
      <li><b>Health</b> shows every PC's disk, antivirus and updates. Right-click a PC → <b>Fix in the background</b> for running apps, services, installed apps and commands; on an offline PC, <b>Why is it offline?</b>.</li>
      <li><b>Scan network</b> in the sidebar lists every device on the network, including computers without OfficeSight.</li>
      <li>Employees put files in the <b>Send to Admin</b> folder on their Desktop; they arrive in your Documents → OfficeSight → Received folder.</li>
    </ul>

    <h2 id="troubleshooting">Troubleshooting</h2>
    <h3>A computer doesn't appear</h3>
    <ul>
      <li>Check both are on the same network. Guest Wi-Fi often keeps devices apart.</li>
      <li>On another Wi-Fi? Follow <a href="#wifi">Several Wi-Fi networks</a>.</li>
      <li>Click <b>Add PC</b> and type the computer's IP address.</li>
      <li>Allow the app through the firewall: OfficeSight uses TCP port 47810 and UDP port 47811, and the admin app TCP port 47812 for computers on other Wi-Fi.</li>
    </ul>
    <h3>“Wrong password”</h3>
    <p>That computer was set up with a different office password. Open the employee app on it and choose <b>Change password</b>.</p>
    <h3>A Mac shows a black or empty screen</h3>
    <p>Screen Recording isn't allowed yet. On the Mac open System Settings → Privacy &amp; Security → Screen Recording and turn on OfficeSight Agent. After an update you may need to turn it off and on again.</p>
    <h3>Remote control doesn't move the mouse on a Mac</h3>
    <p>Allow OfficeSight Agent in System Settings → Privacy &amp; Security → Accessibility.</p>
    <h3>A phone shows “Screen viewing is off”</h3>
    <p>Android asks the employee again after every restart. They have a notification on the phone: ask them to tap it, then <b>Start now</b>. They can also open OfficeSight and tap <b>Allow</b> next to Screen viewing.</p>
    <h3>A phone goes offline when the screen is off</h3>
    <p>Turn on <b>Keep running</b> in OfficeSight on the phone. Some brands (Xiaomi, Oppo, Vivo, Samsung) also need OfficeSight set to <b>No restrictions</b> or <b>Unrestricted</b> under Settings → Apps → OfficeSight → Battery.</p>
    <h3>Wake up doesn't work</h3>
    <p>Wake-on-LAN must be on in the computer (BIOS or Energy settings on Windows, “Wake for network access” on a Mac) and the computer must have been online once since installing version 1.3, so OfficeSight knows its network address.</p>

    <h2 id="uninstall">Uninstall</h2>
    <p>Open the employee app on the computer, choose <b>Uninstall</b> and type the office password. On Windows you can also use Settings → Apps. On a phone, open OfficeSight → Settings → <b>Turn off OfficeSight on this phone</b> and type the office password, then uninstall it like any app (turn off Lock protection first). The admin app can simply be deleted.</p>
  </div>
</section>`,
});

pages.push({
  path: "/security", file: "security/index.html", priority: "0.7",
  title: "Security and Privacy: How OfficeSight Protects Your Office | OfficeSight",
  description: "How OfficeSight keeps screens and files private: AES-256 encryption with your office password, no cloud, visible notices for employees, no keylogging and data that stays on your computers.",
  body: `
<section class="page-hero hero">
  <div class="wrap">
    <span class="eyebrow">Security and privacy</span>
    <h1>Your office data. <span class="soft">Stays in your office.</span></h1>
    <p class="lead">OfficeSight has no servers and no accounts. The apps talk directly to each other on your network, encrypted with a key only your office password can make.</p>
  </div>
</section>
<section>
  <div class="wrap grid grid-2">
    <article class="tile big"><div class="icon">${I.lock}</div><h3>Encrypted end to end</h3><p>Every screen, file and command is encrypted with AES-256 and signed with HMAC-SHA256. Each connection uses fresh keys made from your office password (PBKDF2, 200,000 rounds) and random numbers from both sides, so recorded traffic is useless and messages can't be changed or replayed.</p></article>
    <article class="tile big"><div class="icon">${I.globe}</div><h3>No cloud, no accounts</h3><p>Nothing is uploaded anywhere. Reports and screenshots stay on each computer until the admin app asks for them. This website only offers the downloads; it never sees your data.</p></article>
    <article class="tile big"><div class="icon">${I.eye}</div><h3>Visible to employees</h3><p>The OfficeSight icon is always shown, and the employee can open their own activity log from it to see every time a screen was viewed or controlled. The dashboard shows a small preview. Employees can message you or ask for help from the icon.</p></article>
    <article class="tile big"><div class="icon">${I.shield}</div><h3>Hard to switch off, easy to remove</h3><p>The employee app runs as a system service and needs the office password and an administrator account to remove. Every admin action is written to a log on the employee's computer.</p></article>
  </div>
</section>
<section class="band">
  <div class="wrap split">
    <div>
      <h2>What OfficeSight never does. <span class="soft">Ever.</span></h2>
      <ul class="checks">
        <li>${I.check}<span>Never records keystrokes or passwords.</span></li>
        <li>${I.check}<span>Never runs hidden or pretends to be something else.</span></li>
        <li>${I.check}<span>Never uses the camera or microphone.</span></li>
        <li>${I.check}<span>Never sends anything outside your network.</span></li>
      </ul>
    </div>
    <div>
      <h2>Your responsibilities</h2>
      <p class="lead">Monitoring is allowed in many places only when employees are told and the purpose is fair. Tell your team in writing, monitor company computers only, keep the office password safe, and keep screenshots no longer than you need. If you are unsure, ask a local legal adviser.</p>
    </div>
  </div>
</section>`,
});

pages.push({
  path: "/faq", file: "faq/index.html", priority: "0.7",
  title: "OfficeSight FAQ: Monitoring, Mac Support, Security and Setup",
  description: "Answers about OfficeSight: price, Mac support, internet needs, employee notices, keystrokes, security, performance and the first launch on a Mac.",
  schema: [faqSchema(faqs)],
  body: `
<section class="page-hero">
  <div class="wrap">
    <span class="eyebrow">FAQ</span>
    <h1>Questions. <span class="soft">And straight answers.</span></h1>
    <p class="lead">Can't find your answer? See the <a href="/setup#troubleshooting">troubleshooting guide</a>.</p>
  </div>
</section>
<section style="padding-top:16px"><div class="wrap">${faqHtml(faqs)}</div></section>`,
});

pages.push({
  path: "/changelog", file: "changelog/index.html", priority: "0.5",
  title: "What's New in OfficeSight | Release Notes",
  description: `Release notes for OfficeSight. Version ${VERSION} adds an attendance and salary sheet, PC health, background fix tools, a fair-monitoring notice and use from outside the office.`,
  body: `
<section class="page-hero">
  <div class="wrap doc">
    <span class="eyebrow">Release notes</span>
    <h1>What's new. <span class="soft">Every release.</span></h1>
    <h2>Version ${VERSION} <span class="muted" style="font-size:18px;font-weight:400">· ${RELEASED} · Windows</span></h2>
    <ul>
      <li>Attendance: a month sheet with present, late, half day, absent, weekly off and holidays, total hours, paid days and pay from a monthly salary. Your own rules for start time, grace minutes, half day and late marks. Fix any day; export for Excel.</li>
      <li>Employees can ask to fix their time (for example a forgotten start) from the OfficeSight icon; you approve or decline in one click and they get a message.</li>
      <li>Fair idle time: after time away from the PC, employees can say meeting, phone call or other work, and it counts as working time. Turn it on in Rules.</li>
      <li>Monitoring notice: each employee reads what is recorded and confirms it; PC details show when. Employees can open <b>My day</b> and <b>What my administrator did</b> from the OfficeSight icon.</li>
      <li>Private apps: banking and password apps, and any apps you list in Rules, are blurred in screenshots and previews.</li>
      <li>PC health: disk, antivirus, firewall, waiting restart and memory for every PC on one page, with an inventory you can export. PCs send an alert by themselves when something needs attention.</li>
      <li>Fix in the background: end a stuck app, start, stop or restart a service, list installed apps or run a command on a PC without taking over the screen. The employee gets a short notice.</li>
      <li>Why is it offline?: right-click an offline PC for a plain-words answer (off, OfficeSight not running, blocked by a firewall, on another network) and a wake-up button.</li>
      <li>Use from outside the office: Settings → Use from outside the office explains the options and lets the admin app search the office network over your own VPN. See the setup guide.</li>
    </ul>
    <h2>Version 1.3.0 <span class="muted" style="font-size:18px;font-weight:400">· 2026-12-12</span></h2>
    <ul>
      <li>Android apps: the employee app for office phones and the admin app for your own phone (Android 8 or newer). Windows and Mac admin apps show phones under Android phones.</li>
      <li>Mac apps: the employee app and the admin app for macOS 13 or newer, with the same features as Windows.</li>
      <li>Network map: a tree of Windows PCs, Macs, your groups and every other device on the network.</li>
      <li>Groups for computers, like Reception or Lab.</li>
      <li>PC details: system, model, processor, memory, disk, addresses, battery and uptime.</li>
      <li>Alerts for blocked apps, USB drives and stopped Mac agents.</li>
      <li>Work hours for app and website blocks.</li>
      <li>Wake-on-LAN for computers that are off, and “Open a website” on an employee's computer.</li>
      <li>Computers on several office Wi-Fi networks in one list, when they can reach the admin computer (see the setup guide).</li>
      <li>New black-and-white look and black logo in both apps, on Windows and Mac. The viewing notice is now black; the control notice stays red.</li>
      <li>New name: HCL Office Connect is now OfficeSight. Existing installs move over automatically.</li>
    </ul>
    <h2>Version 1.2.0</h2>
    <ul><li>New look in light and dark, one-window setup, lighter on every computer.</li></ul>
  </div>
</section>`,
});

pages.push({
  path: "/privacy", file: "privacy/index.html", priority: "0.3",
  title: "Privacy Policy | OfficeSight",
  description: "The OfficeSight privacy policy: what the apps store, where it stays, and what this website collects.",
  body: `
<section class="page-hero">
  <div class="wrap doc">
    <span class="eyebrow">Legal</span>
    <h1>Privacy policy</h1>
    <p class="muted">Last updated ${RELEASED}</p>
    <h2>The apps</h2>
    <p>OfficeSight runs entirely on the computers of the organisation that installs it. The organisation decides who is monitored and is responsible for informing employees and for following local law. The makers of OfficeSight receive no screens, files, reports, screenshots, names or other data from the apps.</p>
    <p>The employee app stores, on the employee's computer: a minute-by-minute activity log (app name, window title, working or idle), small screenshots at the interval the admin sets, kept for the days the admin sets, the office rules, and a log of admin actions. The admin app stores, on the admin's computer: the list of known computers, the rules, its activity log and files received from employees.</p>
    <p>The apps do not record keystrokes or passwords and do not use cameras or microphones.</p>
    <h2>This website</h2>
    <p>This website is static. It sets no cookies and has no analytics, ads or tracking. Our hosting provider (Google Firebase Hosting) processes standard request data such as IP addresses to deliver pages and protect the service.</p>
    <h2>Questions</h2>
    <p>See the <a href="/contact">contact page</a>.</p>
  </div>
</section>`,
});

pages.push({
  path: "/terms", file: "terms/index.html", priority: "0.3",
  title: "Terms of Use | OfficeSight",
  description: "Terms for downloading and using OfficeSight, including lawful and transparent use only.",
  body: `
<section class="page-hero">
  <div class="wrap doc">
    <span class="eyebrow">Legal</span>
    <h1>Terms of use</h1>
    <p class="muted">Last updated ${RELEASED}</p>
    <h2>Use it openly and lawfully</h2>
    <p>You may use OfficeSight only on computers that you or your organisation own or manage, only after informing the people who use them, and only in line with the law where you operate. Do not use it to monitor people without their knowledge, on personal devices, or for any unlawful purpose.</p>
    <h2>No warranty</h2>
    <p>OfficeSight is provided free of charge, “as is”, without warranty of any kind. To the extent the law allows, the makers are not liable for any damages arising from its use. Keep backups of important data.</p>
    <h2>Your office password</h2>
    <p>Anyone who knows your office password can view and control the computers. Keep it secret and change it if you think someone else knows it.</p>
  </div>
</section>`,
});

pages.push({
  path: "/contact", file: "contact/index.html", priority: "0.4",
  title: "Contact OfficeSight | Help and Support",
  description: "How to get help with OfficeSight: setup guide, troubleshooting, FAQ and contact details.",
  body: `
<section class="page-hero">
  <div class="wrap doc">
    <span class="eyebrow">Contact</span>
    <h1>Get help. <span class="soft">We'll sort it out.</span></h1>
    <p class="lead">Most questions are answered in a minute by the guides below.</p>
    <div class="grid grid-2" style="margin-top:24px">
      <a class="tile" href="/setup" style="text-decoration:none;color:inherit"><div class="icon">${I.files}</div><h3>Setup guide</h3><p>Installing on Windows and Mac, permissions and daily use.</p></a>
      <a class="tile" href="/setup#troubleshooting" style="text-decoration:none;color:inherit"><div class="icon">${I.info}</div><h3>Troubleshooting</h3><p>Computers not showing, wrong password, Mac permissions.</p></a>
    </div>
    ${CONTACT_EMAIL ? `<h2>Email us</h2><p>Write to <a href="mailto:${CONTACT_EMAIL}">${CONTACT_EMAIL}</a>. Please don't send screenshots that show patient or customer data.</p>` : `<h2>Still stuck?</h2><p>Ask the person who set up OfficeSight in your office. They can see every computer's status and logs in the admin app.</p>`}
  </div>
</section>`,
});

// ---------- 404 ----------
const notFound = page({
  path: "/404", title: "Page not found | OfficeSight", description: "This page doesn't exist.",
  body: `<section class="page-hero"><div class="wrap doc"><h1>Page not found</h1><p class="lead">The page you're looking for isn't here.</p><div class="ctas"><a class="btn btn-primary" href="/">Go to the home page</a><a class="btn btn-tonal" href="/download">Downloads</a></div></div></section>`,
});

// ---------- write ----------
mkdirSync(join(pub, "assets"), { recursive: true });
copyFileSync(join(here, "src", "site.css"), join(pub, "assets", "site.css"));
for (const p of pages) {
  const out = join(pub, p.file);
  mkdirSync(dirname(out), { recursive: true });
  writeFileSync(out, page(p));
}
writeFileSync(join(pub, "404.html"), notFound.replace('<link rel="canonical" href="https://officesight-app.web.app/404">', '<meta name="robots" content="noindex">'));

writeFileSync(join(pub, "sitemap.xml"), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${pages.map((p) => `  <url><loc>${SITE}${p.path === "/" ? "/" : p.path}</loc><lastmod>${RELEASED}</lastmod><priority>${p.priority}</priority></url>`).join("\n")}
</urlset>
`);
writeFileSync(join(pub, "robots.txt"), `User-agent: *\nAllow: /\n\nSitemap: ${SITE}/sitemap.xml\n`);
writeFileSync(join(pub, "site.webmanifest"), JSON.stringify({
  name: "OfficeSight", short_name: "OfficeSight", start_url: "/", display: "standalone", background_color: "#f8fafd", theme_color: "#18181b",
  icons: [{ src: "/icon-192.png", sizes: "192x192", type: "image/png" }, { src: "/icon-512.png", sizes: "512x512", type: "image/png" }],
}, null, 2));
writeFileSync(join(pub, "llms.txt"), `# OfficeSight

> Free office computer monitoring and remote desktop for Windows PCs and Macs on the organisation's own network. Version ${VERSION}.

OfficeSight has two apps. The admin app (Windows 10/11 or macOS 13+) shows every office computer: live screens, remote mouse and keyboard control, two-way file transfer, a network map of Windows PCs, Macs, groups and other devices, rules for apps, websites and USB drives (optionally only in work hours), daily work reports, screenshot history, alerts, messages and help requests, lock screen, restart, shut down, sign out and Wake-on-LAN. The employee app runs on each computer as a system service, starts after every restart and always shows its icon; the admin sees a small preview of each screen, and every view or control session is written to an activity log the employee can open from the OfficeSight icon. It never records keystrokes or passwords.

Everything is encrypted (AES-256-CBC + HMAC-SHA256, key from the office password via PBKDF2-SHA256, 200,000 rounds) and stays on the local network; there are no accounts or cloud servers. Employees must be told in writing before it is installed.

## Pages
${pages.map((p) => `- [${p.title.split(" | ")[0]}](${SITE}${p.path === "/" ? "/" : p.path}): ${p.description}`).join("\n")}
`);
console.log(`Built ${pages.length} pages into ${pub}`);
console.log("Downloads:", Object.fromEntries(Object.entries(files).map(([k, v]) => [k, v ? v.size : "missing"])));
