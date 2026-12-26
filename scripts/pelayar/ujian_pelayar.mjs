// Real-browser check of the portal (Playwright). ujian_e2e_penuh.py reads pages without running their scripts, so it cannot see
// a map that stays blank, a menu that is hidden on a phone or a script error. This one clicks through the portal as people do:
//   1. sign-in with TOTP enrolment (dev users only; resets their TOTP through the Keycloak admin API);
//   2. every page with a map draws it when it is opened by clicking a link;
//   3. every menu page on a phone-sized screen: the menu opens, nothing pushes the page sideways, no script error;
//   4. Enter in a table of settings saves the row being edited; a page outside the user's role says so.
// Run after the demo data scripts:  npm install --no-save playwright@1 && node scripts/pelayar/ujian_pelayar.mjs
// PELAYAR=/usr/bin/google-chrome uses an installed browser instead of Playwright's own.
import crypto from "node:crypto";
import { chromium } from "playwright";

const WEB = "http://localhost:5200", KC = "http://localhost:8080", KATA = "Pmhs#Dev2026!";
const gagal = [];
const semak = (ok, mesej) => { console.log((ok ? "OK   " : "FAIL ") + mesej); if (!ok) gagal.push(mesej); };

function totp(rahsia) {
    const b = Buffer.alloc(8);
    b.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
    const h = crypto.createHmac("sha1", rahsia).update(b).digest();
    return String((h.readUInt32BE(h[19] & 15) & 0x7fffffff) % 1e6).padStart(6, "0");
}

async function setSemulaOtp(nama) {
    const borang = new URLSearchParams({ grant_type: "password", client_id: "admin-cli", username: "admin", password: "admin-dev-only" });
    const { access_token } = await (await fetch(`${KC}/realms/master/protocol/openid-connect/token`, { method: "POST", body: borang })).json();
    const headers = { Authorization: `Bearer ${access_token}`, "Content-Type": "application/json" };
    const url = `${KC}/admin/realms/pmhs/users`;
    const [{ id }] = await (await fetch(`${url}?exact=true&username=${nama}`, { headers })).json();
    for (const k of await (await fetch(`${url}/${id}/credentials`, { headers })).json())
        if (k.type === "otp") await fetch(`${url}/${id}/credentials/${k.id}`, { method: "DELETE", headers });
    await fetch(`${url}/${id}`, { method: "PUT", headers, body: JSON.stringify({ requiredActions: ["CONFIGURE_TOTP"] }) });
}

const pelayar = await chromium.launch(process.env.PELAYAR ? { executablePath: process.env.PELAYAR } : {});

async function logMasuk(nama) {
    await setSemulaOtp(nama);
    const c = await pelayar.newContext({ viewport: { width: 1440, height: 900 } });
    const p = await c.newPage();
    await p.goto(WEB + "/log-masuk");
    await p.fill("#username", nama);
    await p.fill("#password", KATA);
    await p.click("#kc-login");
    await p.fill("#totp", totp(await p.locator("#totpSecret").getAttribute("value")));
    await p.click("#saveTOTPBtn");
    await p.waitForURL(WEB + "/**");
    const keadaan = await c.storageState();
    await c.close();
    return keadaan;
}

/** A page on which script errors fail the run. Background map tiles come from outside, so they are answered here. */
async function halaman(storageState, pilihan = {}) {
    const c = await pelayar.newContext({ viewport: { width: 1440, height: 900 }, storageState, ...pilihan });
    await c.route(/tile\.openstreetmap\.org/, r => r.fulfill({ status: 204, body: "" }));
    const p = await c.newPage();
    p.setDefaultTimeout(15000);
    p.on("pageerror", e => semak(false, `script error on ${p.url()}: ${e.message}`));
    return p;
}

const pentadbir = await logMasuk("pentadbir");
const bppp = await logMasuk("bppp1");

console.log("--- maps after clicking a link");
{
    const p = await halaman(pentadbir);
    const peta = async nama => {
        const ada = await p.locator("main canvas.maplibregl-canvas").first().waitFor().then(() => true, () => false);
        semak(ada, `${nama}: map drawn (${p.url().replace(WEB, "")})`);
    };
    for (const [nama, href] of [["dashboard", "/"], ["live map", "/telematik/peta-langsung"], ["zones", "/pentadbiran/zon"],
        ["journey planner", "/perancang"], ["stop board", "/perancang/hentian"]]) {
        await p.goto(WEB + "/kualiti-data");
        const pautan = p.locator(`#menu-utama a[href="${href}"]`);
        const kumpulan = p.locator("#menu-utama details", { has: p.locator(`a[href="${href}"]`) });
        if (await kumpulan.count()) await kumpulan.locator("summary").click();
        await Promise.all([p.waitForURL(WEB + href), pautan.click()]);
        await peta(nama);
    }
    for (const [nama, dari, corak] of [["track playback", "/amaran", "/telematik/main-semula?no="], ["crash recording", "/telematik/rakaman", "/telematik/main-semula?rakaman="],
        ["bus route", "/bas/laluan", "/bas/laluan/"], ["bus trip", "/bas/perjalanan", "/bas/perjalanan/"]]) {
        await p.goto(WEB + dari);
        const pautan = p.locator(`main tbody a[href^="${corak}"]`).first();
        if (!await pautan.count()) { semak(false, `${nama}: no row to open on ${dari} (demo data missing?)`); continue; }
        await Promise.all([p.waitForURL(u => u.href.startsWith(WEB + corak)), pautan.click()]);
        await peta(nama);
    }
}

console.log("--- phone");
{
    const p = await halaman(pentadbir, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    await p.goto(WEB + "/");
    const menu = p.locator("#menu-utama");
    semak(!await menu.isVisible(), "menu is folded at first");
    await p.tap("[data-menu]");
    semak(await menu.isVisible(), "menu button opens the menu");
    const pautan = [...new Set(await menu.locator("a").evaluateAll(a => a.map(x => x.getAttribute("href"))))];
    semak(pautan.length > 40, `menu lists the administrator's pages (${pautan.length})`);
    for (const h of pautan) {
        const r = await p.goto(WEB + h);
        const lebih = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        semak(r.status() < 400 && lebih <= 2, `${h} fits the screen (${r.status()}, ${lebih} px too wide)`);
    }
}

console.log("--- search and notification settings");
{
    const p = await halaman(pentadbir);
    await p.goto(WEB + "/amaran");
    const href = await p.locator('main a[href^="/telematik/main-semula?no="]').first().getAttribute("href").catch(() => null);
    const no = href ? new URL(href, WEB).searchParams.get("no") : null;
    semak(!!no, "a vehicle to search for (demo data)");
    if (no) {
        await p.fill("#carian-atas", no.toLowerCase());
        await Promise.all([p.waitForURL(/\/carian\?q=/), p.press("#carian-atas", "Enter")]);
        const hasil = p.locator(`[data-testid="carian-kenderaan"] a[href="/telematik/peta-langsung?no=${no}"]`);
        semak(await hasil.count() === 1, `top-bar search finds ${no}`);
        if (await hasil.count()) {
            await Promise.all([p.waitForURL(u => u.href.includes("/telematik/peta-langsung")), hasil.click()]);
            semak(await p.locator("main canvas.maplibregl-canvas").first().waitFor().then(() => true, () => false), "search result opens the live map");
        }
    }

    await p.goto(WEB + "/notifikasi");
    await Promise.all([p.waitForURL(WEB + "/notifikasi/tetapan"), p.click('main a[href="/notifikasi/tetapan"]')]);
    const kotak = p.locator('input[name="Aplikasi"]:not([disabled])').first();
    const jenis = await kotak.getAttribute("value");
    const sekarang = await kotak.isChecked();
    const tukar = async nilai => {
        await p.goto(WEB + "/notifikasi/tetapan");
        await p.locator(`input[name="Aplikasi"][value="${jenis}"]`).setChecked(nilai);
        await Promise.all([p.waitForURL(/mesej=/), p.click('[data-testid="borang-keutamaan"] button[type="submit"]')]);
    };
    await tukar(!sekarang);
    semak(await p.locator(`input[name="Aplikasi"][value="${jenis}"]`).isChecked() === !sekarang, `notification setting for ${jenis} is saved`);
    await tukar(sekarang);
    semak(await p.locator('input[name="Aplikasi"][disabled]').count() > 0, "critical notification types cannot be turned off");
}

console.log("--- settings and refusals");
{
    const p = await halaman(pentadbir);
    const kunci = "papan_pemuka.minit_aktif", medan = p.locator(`[name="nilai-${kunci}"]`);
    const simpan = async nilai => {
        await p.goto(WEB + "/pentadbiran/parameter");
        await medan.fill(nilai);
        await Promise.all([p.waitForURL(/mesej=/), medan.press("Enter")]);
    };
    await p.goto(WEB + "/pentadbiran/parameter");
    const asal = await medan.inputValue(), baharu = String(Number(asal) + 1);
    await simpan(baharu);
    semak(await medan.inputValue() === baharu, `Enter saves the parameter being edited (${asal} -> ${await medan.inputValue()})`);
    await simpan(asal);

    const q = await halaman(bppp);
    const r = await q.goto(WEB + "/pentadbiran/pengguna");
    semak(r.status() === 403 && await q.locator("h1", { hasText: "Tiada kebenaran" }).count() === 1, `officer on an administrator page is told so (${r.status()})`);
}

await pelayar.close();
console.log();
if (gagal.length) {
    console.log(`${gagal.length} check(s) failed:\n  - ${gagal.join("\n  - ")}`);
    process.exit(1);
}
console.log("Browser test passed");
