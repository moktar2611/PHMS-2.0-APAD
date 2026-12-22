// Anti-robot check for public forms marked data-cabaran (complaint, rating). Before the form is sent the browser fetches
// a challenge from /awam/cabaran and tries numbers until SHA-256(salt + n) matches (proof of work, ALTCHA-compatible,
// no third-party service). The answer goes in the hidden input [data-bukti]. Delegated listener, so it also works
// after Blazor's enhanced navigation.
(function () {
  "use strict";
  if (window.pmhsCabaran) return;
  window.pmhsCabaran = true;

  const hex = (buf) => Array.from(new Uint8Array(buf), (b) => b.toString(16).padStart(2, "0")).join("");
  const enc = new TextEncoder();

  async function selesaikan(c) {
    for (let n = 0; n <= c.maxnumber; n++) {
      if (hex(await crypto.subtle.digest("SHA-256", enc.encode(c.salt + n))) === c.challenge) return n;
    }
    return null;
  }

  document.addEventListener("submit", async (e) => {
    const borang = e.target;
    if (!(borang instanceof HTMLFormElement) || !borang.hasAttribute("data-cabaran")) return;
    const input = borang.querySelector("[data-bukti]");
    if (!input || input.value) return; // already solved: let it go
    e.preventDefault();
    const status = borang.querySelector("[data-cabaran-status]");
    const butang = borang.querySelector("button[type=submit]");
    const tulis = (t) => { if (status) status.textContent = t; };
    if (butang) butang.disabled = true;
    tulis(pmhsT("Mengesahkan anda bukan robot..."));
    try {
      const res = await fetch("/awam/cabaran", { cache: "no-store", headers: { Accept: "application/json" } });
      if (!res.ok) throw new Error(res.status);
      const c = await res.json();
      if (c.aktif) {
        if (!window.crypto || !crypto.subtle) throw new Error("crypto");
        const n = await selesaikan(c);
        if (n === null) throw new Error("tiada jawapan");
        input.value = btoa(JSON.stringify({ algorithm: c.algorithm, challenge: c.challenge, number: n, salt: c.salt, signature: c.signature }));
      } else {
        input.value = "-";
      }
      tulis("");
      if (butang) butang.disabled = false;
      borang.requestSubmit ? borang.requestSubmit(butang || undefined) : borang.submit();
    } catch (err) {
      if (butang) butang.disabled = false;
      tulis(pmhsT("Pengesahan anti-robot gagal. Semak sambungan internet dan cuba lagi."));
    }
  });
})();
