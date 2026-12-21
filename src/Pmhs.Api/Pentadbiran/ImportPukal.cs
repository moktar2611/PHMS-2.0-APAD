using System.Globalization;
using System.Security.Claims;
using System.Text;
using Dapper;
using Npgsql;
using Pmhs.Api.Pemandu;

namespace Pmhs.Api.Pentadbiran;

/// <summary>One problem in an import file. Baris counts lines as a spreadsheet shows them (header = 1).</summary>
public sealed record RalatImport(int Baris, string Medan, string Mesej);

/// <summary>Outcome of a check (Dijalankan = false) or an import. Ralat is capped at 500 entries; BilanganRalat is the total.</summary>
public sealed record HasilImport(string Jenis, bool Dijalankan, int Jumlah, int Baharu, int DiKemasKini, int Dilangkau,
    int BilanganRalat, IReadOnlyList<RalatImport> Ralat);

/// <summary>
/// Bulk CSV import of companies, vehicles and drivers (PMHS 1.0 migration, onboarding a batch of operators).
/// Every row goes through the same checks as the admin forms, plus references (company, mode, permit category, energy
/// type) and duplicates in the file. Nothing is written unless the whole file is clean, and then all rows go in one
/// transaction. Existing records are skipped (sedia=LANGKAU, default) or updated (sedia=KEMASKINI). A driver's IC never
/// changes on update. New drivers get their agency data from job SEGAR_AGENSI_PEMANDU.
/// </summary>
public static class ImportPukal
{
    public const string KunciBarisMaks = "import.baris_maks";
    private const int SaizMaksBait = 20 * 1024 * 1024;
    private const int RalatMaks = 500;

    public static readonly IReadOnlyDictionary<string, string[]> Lajur = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["syarikat"] = ["id", "nama", "no_lesen", "aktif"],
        ["kenderaan"] =
        [
            "no_pendaftaran", "syarikat_id", "mod_kod", "had_laju_kmj", "aktif", "kategori_permit", "no_permit", "permit_luput",
            "kapasiti_penumpang", "btm_kg", "bdm_kg", "puspakom_luput", "puspakom_keputusan", "jenis_tenaga", "tahun_dibuat",
        ],
        ["pemandu"] = ["no_kp", "nama", "no_telefon", "syarikat_id", "status"],
    };

    private static readonly Dictionary<string, string[]> Contoh = new(StringComparer.Ordinal)
    {
        ["syarikat"] = ["SYK100", "Contoh Ekspres Sdn Bhd", "LPKP-12345", "1"],
        ["kenderaan"] = ["WXY1234", "SYK100", "BAS_EKSPRES", "", "1", "", "", "", "44", "", "", "2027-06-30", "LULUS", "", "2019"],
        ["pemandu"] = ["900101145678", "Ali bin Abu", "0123456789", "SYK100", "AKTIF"],
    };

    public static RouteGroupBuilder MapImportPukal(this RouteGroupBuilder admin)
    {
        admin.MapGet("/import/{jenis}/templat.csv", Templat);
        admin.MapPost("/import/{jenis}", Import);
        return admin;
    }

    private static IResult Templat(string jenis)
    {
        if (!Lajur.TryGetValue(jenis, out var lajur)) return TypedResults.NotFound();
        var csv = string.Join(',', lajur) + "\r\n" + string.Join(',', Contoh[jenis]) + "\r\n";
        return TypedResults.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", $"templat-{jenis}.csv");
    }

    private static async Task<IResult> Import(string jenis, bool? semak, string? sedia, HttpRequest req, ClaimsPrincipal user,
        NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (!Lajur.ContainsKey(jenis)) return TypedResults.NotFound();
        var kemasKini = string.Equals(sedia, "KEMASKINI", StringComparison.OrdinalIgnoreCase);
        if (sedia is not null && !kemasKini && !string.Equals(sedia, "LANGKAU", StringComparison.OrdinalIgnoreCase))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["sedia"] = ["Pilihan rekod sedia ada mesti LANGKAU atau KEMASKINI."] });
        if (req.ContentLength > SaizMaksBait) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["fail"] = ["Fail melebihi 20 MB."] });

        string teks;
        using (var baca = new StreamReader(req.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            var penimbal = new char[64 * 1024];
            var sb = new StringBuilder();
            int n;
            while ((n = await baca.ReadAsync(penimbal, ct)) > 0)
            {
                sb.Append(penimbal, 0, n);
                if (sb.Length > SaizMaksBait) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["fail"] = ["Fail melebihi 20 MB."] });
            }
            teks = sb.ToString();
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        var maks = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciBarisMaks, 20000);
        var hasil = await ProsesAsync(conn, jenis, teks, maks, kemasKini, semak != false, JejakAudit.Pelaku(user), audit, ct);
        if (hasil.Dijalankan || semak != false) return TypedResults.Ok(hasil);
        return TypedResults.UnprocessableEntity(hasil); // asked to import, but the file has errors: nothing written
    }

    /// <summary>Checks (and, when <paramref name="semakSahaja"/> is false and the file is clean, writes) one file.</summary>
    internal static async Task<HasilImport> ProsesAsync(NpgsqlConnection conn, string jenis, string teks, int barisMaks, bool kemasKini,
        bool semakSahaja, string oleh, JejakAudit? audit, CancellationToken ct)
    {
        var ralat = new List<RalatImport>();
        var jadual = BacaCsv(teks);
        if (jadual.Count == 0)
            return Gagal(jenis, 0, [new RalatImport(1, "", "Fail kosong.")]);

        var kepala = jadual[0].Select(h => h.Trim().ToLowerInvariant().Replace(' ', '_')).ToArray();
        var dikenali = Lajur[jenis];
        var indeks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < kepala.Length; i++)
        {
            if (kepala[i] == "") continue;
            if (!dikenali.Contains(kepala[i])) ralat.Add(new RalatImport(1, kepala[i], $"Lajur '{kepala[i]}' tidak dikenali. Lajur yang sah: {string.Join(", ", dikenali)}."));
            else if (!indeks.TryAdd(kepala[i], i)) ralat.Add(new RalatImport(1, kepala[i], $"Lajur '{kepala[i]}' berulang."));
        }
        var wajib = jenis switch { "syarikat" => new[] { "id", "nama" }, "kenderaan" => ["no_pendaftaran", "syarikat_id", "mod_kod"], _ => ["no_kp", "nama"] };
        foreach (var w in wajib.Where(w => !indeks.ContainsKey(w))) ralat.Add(new RalatImport(1, w, $"Lajur wajib '{w}' tiada."));
        var baris = jadual.Skip(1).Select((r, i) => (No: i + 2, Sel: r)).Where(r => r.Sel.Any(s => !string.IsNullOrWhiteSpace(s))).ToList();
        if (baris.Count == 0) ralat.Add(new RalatImport(1, "", "Tiada baris data."));
        if (baris.Count > barisMaks) ralat.Add(new RalatImport(1, "", $"Fail mempunyai {baris.Count} baris; maksimum {barisMaks} (Parameter sistem {KunciBarisMaks})."));
        if (ralat.Count > 0) return Gagal(jenis, baris.Count, ralat);

        string? Nilai((int No, string[] Sel) r, string lajur) =>
            indeks.TryGetValue(lajur, out var i) && i < r.Sel.Length && !string.IsNullOrWhiteSpace(r.Sel[i]) ? r.Sel[i].Trim() : null;

        return jenis switch
        {
            "syarikat" => await SyarikatAsync(conn, baris, Nilai, kemasKini, semakSahaja, oleh, audit, ct),
            "kenderaan" => await KenderaanAsync(conn, baris, Nilai, kemasKini, semakSahaja, audit, ct),
            _ => await PemanduAsync(conn, baris, Nilai, kemasKini, semakSahaja, oleh, audit, ct),
        };
    }

    private delegate string? Pembaca((int No, string[] Sel) r, string lajur);

    // ---------- Companies ----------

    private static async Task<HasilImport> SyarikatAsync(NpgsqlConnection conn, List<(int No, string[] Sel)> baris, Pembaca n,
        bool kemasKini, bool semakSahaja, string oleh, JejakAudit? audit, CancellationToken ct)
    {
        var ralat = new List<RalatImport>();
        var sedia = (await conn.QueryAsync<string>(new CommandDefinition("SELECT id FROM teras.syarikat", cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);
        var dilihat = new Dictionary<string, int>(StringComparer.Ordinal);
        var sah = new List<SyarikatMasuk>();
        foreach (var r in baris)
        {
            var aktif = Boolean(n(r, "aktif"), r.No, "aktif", ralat);
            var s = new SyarikatMasuk(RujukanEndpoints.NormalkanIdSyarikat(n(r, "id")), n(r, "nama") ?? "", n(r, "no_lesen"), aktif ?? true);
            foreach (var (medan, mesej) in RujukanEndpoints.SahkanSyarikat(s)) ralat.Add(new RalatImport(r.No, Lajur_(medan), mesej[0]));
            if (s.Id != "" && !dilihat.TryAdd(s.Id, r.No)) ralat.Add(new RalatImport(r.No, "id", $"ID {s.Id} berulang (juga di baris {dilihat[s.Id]})."));
            sah.Add(s);
        }
        var baharu = sah.Where(s => !sedia.Contains(s.Id)).ToList();
        var lama = sah.Where(s => sedia.Contains(s.Id)).ToList();
        var hasil = Ringkas("syarikat", baris.Count, baharu.Count, kemasKini ? lama.Count : 0, kemasKini ? 0 : lama.Count, ralat);
        if (ralat.Count > 0 || semakSahaja) return hasil;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO teras.syarikat (id, nama, no_lesen, aktif) VALUES (@Id, @Nama, @NoLesen, @Aktif)", baharu, tx, cancellationToken: ct));
        if (kemasKini)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE teras.syarikat SET nama = @Nama, no_lesen = @NoLesen, aktif = @Aktif, dikemas_kini_pada = now() WHERE id = @Id", lama, tx, cancellationToken: ct));
        await AuditAsync(audit, hasil, baharu.Select(s => s.Id), conn, tx, ct);
        await tx.CommitAsync(ct);
        return hasil with { Dijalankan = true };
    }

    // ---------- Vehicles ----------

    private static async Task<HasilImport> KenderaanAsync(NpgsqlConnection conn, List<(int No, string[] Sel)> baris, Pembaca n,
        bool kemasKini, bool semakSahaja, JejakAudit? audit, CancellationToken ct)
    {
        var ralat = new List<RalatImport>();
        var syarikat = await SetAsync(conn, "SELECT id FROM teras.syarikat", ct);
        var mod = await SetAsync(conn, "SELECT kod FROM teras.mod_kenderaan WHERE aktif", ct);
        var kategori = await SetAsync(conn, "SELECT kod FROM teras.kategori_permit", ct);
        var tenaga = await SetAsync(conn, "SELECT kod FROM karbon.jenis_tenaga", ct);
        var sedia = await SetAsync(conn, "SELECT no_pendaftaran FROM teras.kenderaan", ct);
        var dilihat = new Dictionary<string, int>(StringComparer.Ordinal);
        var sah = new List<KenderaanMasuk>();
        foreach (var r in baris)
        {
            var k = new KenderaanMasuk(
                RujukanEndpoints.NormalkanNoPendaftaran(n(r, "no_pendaftaran")),
                RujukanEndpoints.NormalkanIdSyarikat(n(r, "syarikat_id")),
                (n(r, "mod_kod") ?? "").ToUpperInvariant(),
                Integer(n(r, "had_laju_kmj"), r.No, "had_laju_kmj", ralat),
                Boolean(n(r, "aktif"), r.No, "aktif", ralat) ?? true,
                n(r, "kategori_permit")?.ToUpperInvariant(),
                n(r, "no_permit")?.ToUpperInvariant(),
                Tarikh(n(r, "permit_luput"), r.No, "permit_luput", ralat),
                Integer(n(r, "kapasiti_penumpang"), r.No, "kapasiti_penumpang", ralat),
                Integer(n(r, "btm_kg"), r.No, "btm_kg", ralat),
                Integer(n(r, "bdm_kg"), r.No, "bdm_kg", ralat),
                Tarikh(n(r, "puspakom_luput"), r.No, "puspakom_luput", ralat),
                n(r, "puspakom_keputusan")?.ToUpperInvariant(),
                n(r, "jenis_tenaga")?.ToUpperInvariant(),
                Integer(n(r, "tahun_dibuat"), r.No, "tahun_dibuat", ralat));
            foreach (var (medan, mesej) in RujukanEndpoints.SahkanKenderaan(k)) ralat.Add(new RalatImport(r.No, Lajur_(medan), mesej[0]));
            if (k.SyarikatId != "" && !syarikat.Contains(k.SyarikatId)) ralat.Add(new RalatImport(r.No, "syarikat_id", $"Syarikat {k.SyarikatId} tidak wujud. Import syarikat dahulu."));
            if (k.ModKod != "" && !mod.Contains(k.ModKod)) ralat.Add(new RalatImport(r.No, "mod_kod", $"Mod {k.ModKod} tidak wujud atau tidak aktif."));
            if (k.KategoriPermit is { } kp && !kategori.Contains(kp)) ralat.Add(new RalatImport(r.No, "kategori_permit", $"Kategori permit {kp} tidak wujud."));
            if (k.JenisTenaga is { } jt && !tenaga.Contains(jt)) ralat.Add(new RalatImport(r.No, "jenis_tenaga", $"Jenis tenaga {jt} tidak wujud."));
            if (k.NoPendaftaran != "" && !dilihat.TryAdd(k.NoPendaftaran, r.No))
                ralat.Add(new RalatImport(r.No, "no_pendaftaran", $"No. pendaftaran {k.NoPendaftaran} berulang (juga di baris {dilihat[k.NoPendaftaran]})."));
            sah.Add(k);
        }
        var baharu = sah.Where(k => !sedia.Contains(k.NoPendaftaran)).ToList();
        var lama = sah.Where(k => sedia.Contains(k.NoPendaftaran)).ToList();
        var hasil = Ringkas("kenderaan", baris.Count, baharu.Count, kemasKini ? lama.Count : 0, kemasKini ? 0 : lama.Count, ralat);
        if (ralat.Count > 0 || semakSahaja) return hasil;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO teras.kenderaan (no_pendaftaran, syarikat_id, mod_kod, had_laju_kmj, aktif, kategori_permit, no_permit, permit_luput,
                kapasiti_penumpang, btm_kg, bdm_kg, puspakom_luput, puspakom_keputusan, jenis_tenaga, tahun_dibuat)
            VALUES (@NoPendaftaran, @SyarikatId, @ModKod, @HadLajuKmj, @Aktif, @KategoriPermit, @NoPermit, @PermitLuput,
                @KapasitiPenumpang, @BtmKg, @BdmKg, @PuspakomLuput, @PuspakomKeputusan, @JenisTenaga, @TahunDibuat)
            """, baharu, tx, cancellationToken: ct));
        if (kemasKini)
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE teras.kenderaan SET syarikat_id = @SyarikatId, mod_kod = @ModKod, had_laju_kmj = @HadLajuKmj, aktif = @Aktif,
                    kategori_permit = @KategoriPermit, no_permit = @NoPermit, permit_luput = @PermitLuput, kapasiti_penumpang = @KapasitiPenumpang,
                    btm_kg = @BtmKg, bdm_kg = @BdmKg, puspakom_luput = @PuspakomLuput, puspakom_keputusan = @PuspakomKeputusan,
                    jenis_tenaga = @JenisTenaga, tahun_dibuat = @TahunDibuat, dikemas_kini_pada = now()
                WHERE no_pendaftaran = @NoPendaftaran
                """, lama, tx, cancellationToken: ct));
        await AuditAsync(audit, hasil, baharu.Select(k => k.NoPendaftaran), conn, tx, ct);
        await tx.CommitAsync(ct);
        return hasil with { Dijalankan = true };
    }

    // ---------- Drivers ----------

    private sealed record BarisPemandu(string Kp, string Nama, string? Telefon, string? SyarikatId, string Status, string KodQr);

    private static async Task<HasilImport> PemanduAsync(NpgsqlConnection conn, List<(int No, string[] Sel)> baris, Pembaca n,
        bool kemasKini, bool semakSahaja, string oleh, JejakAudit? audit, CancellationToken ct)
    {
        var ralat = new List<RalatImport>();
        var syarikat = await SetAsync(conn, "SELECT id FROM teras.syarikat", ct);
        var dilihat = new Dictionary<string, int>(StringComparer.Ordinal);
        var sah = new List<BarisPemandu>();
        foreach (var r in baris)
        {
            var kpMentah = n(r, "no_kp");
            var nama = n(r, "nama");
            var telefon = n(r, "no_telefon");
            foreach (var (medan, mesej) in PemanduEndpoints.Sahkan(kpMentah, nama, telefon)) ralat.Add(new RalatImport(r.No, Lajur_(medan), mesej[0]));
            var status = (n(r, "status") ?? "AKTIF").ToUpperInvariant();
            if (!PemanduEndpoints.StatusPemandu.Contains(status)) ralat.Add(new RalatImport(r.No, "status", "Status mesti AKTIF, DIGANTUNG atau TIDAK_AKTIF."));
            var sy = n(r, "syarikat_id") is { } s ? RujukanEndpoints.NormalkanIdSyarikat(s) : null;
            if (sy is not null && !syarikat.Contains(sy)) ralat.Add(new RalatImport(r.No, "syarikat_id", $"Syarikat {sy} tidak wujud. Import syarikat dahulu."));
            var kp = RepositoriPemandu.NormalkanKp(kpMentah);
            if (kp is not null && !dilihat.TryAdd(kp, r.No))
                ralat.Add(new RalatImport(r.No, "no_kp", $"No. KP {RepositoriPemandu.TopengKp(kp)} berulang (juga di baris {dilihat[kp]})."));
            if (kp is not null) sah.Add(new BarisPemandu(kp, nama?.Trim() ?? "", telefon, sy, status, RepositoriPemandu.KodQrBaharu()));
        }

        // Which ICs already exist (looked up through the keyed index, so plain ICs are never compared in SQL).
        var sedia = sah.Count == 0 ? [] : (await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT k FROM unnest(@kp::text[]) k WHERE EXISTS (SELECT 1 FROM pemandu.pemandu d WHERE d.no_kp_indeks = pemandu.kp_indeks(k))
            """, new { kp = sah.Select(p => p.Kp).ToArray() }, cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);
        var baharu = sah.Where(p => !sedia.Contains(p.Kp)).ToList();
        var lama = sah.Where(p => sedia.Contains(p.Kp)).ToList();
        var hasil = Ringkas("pemandu", baris.Count, baharu.Count, kemasKini ? lama.Count : 0, kemasKini ? 0 : lama.Count, ralat);
        if (ralat.Count > 0 || semakSahaja) return hasil;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO pemandu.pemandu (no_kp, nama, no_telefon, syarikat_id, status, kod_qr, dicipta_oleh)
            VALUES (@Kp, @Nama, @Telefon, @SyarikatId, @Status, @KodQr, @oleh)
            """, baharu.Select(p => new { p.Kp, p.Nama, p.Telefon, p.SyarikatId, p.Status, p.KodQr, oleh }), tx, cancellationToken: ct));
        if (kemasKini)
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE pemandu.pemandu SET nama = @Nama, no_telefon = @Telefon, syarikat_id = @SyarikatId, status = @Status, dikemas_kini_pada = now()
                WHERE no_kp_indeks = pemandu.kp_indeks(@Kp)
                """, lama, tx, cancellationToken: ct));
        await AuditAsync(audit, hasil, baharu.Select(p => RepositoriPemandu.TopengKp(p.Kp)), conn, tx, ct);
        await tx.CommitAsync(ct);
        return hasil with { Dijalankan = true };
    }

    // ---------- Helpers ----------

    private static async Task AuditAsync(JejakAudit? audit, HasilImport h, IEnumerable<string> kunci, NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        if (audit is null) return;
        var senarai = kunci.Take(200).ToArray();
        await audit.RekodAsync(TindakanAudit.ImportPukal, h.Jenis,
            new { h.Jenis, h.Jumlah, h.Baharu, h.DiKemasKini, h.Dilangkau, baharuPertama = senarai }, ct, conn, tx);
    }

    private static HasilImport Ringkas(string jenis, int jumlah, int baharu, int kemasKini, int dilangkau, List<RalatImport> ralat) =>
        new(jenis, false, jumlah, baharu, kemasKini, dilangkau, ralat.Count, ralat.OrderBy(r => r.Baris).Take(RalatMaks).ToList());

    private static HasilImport Gagal(string jenis, int jumlah, List<RalatImport> ralat) => Ringkas(jenis, jumlah, 0, 0, 0, ralat);

    private static async Task<HashSet<string>> SetAsync(NpgsqlConnection conn, string sql, CancellationToken ct) =>
        (await conn.QueryAsync<string>(new CommandDefinition(sql, cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);

    /// <summary>Form field names (camelCase) to CSV column names (snake_case).</summary>
    private static string Lajur_(string medan) =>
        string.Concat(medan.Select((c, i) => char.IsUpper(c) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

    private static int? Integer(string? s, int baris, string lajur, List<RalatImport> ralat)
    {
        if (s is null) return null;
        if (int.TryParse(s.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
        ralat.Add(new RalatImport(baris, lajur, $"'{s}' bukan nombor bulat."));
        return null;
    }

    private static readonly string[] FormatTarikh = ["yyyy-MM-dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "d.M.yyyy"];

    private static DateOnly? Tarikh(string? s, int baris, string lajur, List<RalatImport> ralat)
    {
        if (s is null) return null;
        if (DateOnly.TryParseExact(s, FormatTarikh, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        ralat.Add(new RalatImport(baris, lajur, $"Tarikh '{s}' tidak sah. Guna YYYY-MM-DD atau DD/MM/YYYY."));
        return null;
    }

    private static bool? Boolean(string? s, int baris, string lajur, List<RalatImport> ralat)
    {
        switch (s?.ToUpperInvariant())
        {
            case null: return null;
            case "1" or "Y" or "YA" or "TRUE" or "AKTIF" or "YES": return true;
            case "0" or "N" or "TIDAK" or "FALSE" or "TIDAK_AKTIF" or "NO": return false;
            default:
                ralat.Add(new RalatImport(baris, lajur, $"'{s}' mesti 1/0 atau Ya/Tidak."));
                return null;
        }
    }

    /// <summary>
    /// RFC 4180 CSV: quoted fields with "" escapes and line breaks, CRLF or LF. The separator is a comma, or a semicolon when
    /// the header line has more semicolons than commas (Excel in some regional settings saves CSV with semicolons).
    /// </summary>
    public static List<string[]> BacaCsv(string teks)
    {
        if (teks.Length > 0 && teks[0] == '\uFEFF') teks = teks[1..];
        var akhirKepala = teks.IndexOf('\n');
        var kepala = akhirKepala < 0 ? teks : teks[..akhirKepala];
        var pemisah = kepala.Count(c => c == ';') > kepala.Count(c => c == ',') ? ';' : ',';

        var jadual = new List<string[]>();
        var baris = new List<string>();
        var sel = new StringBuilder();
        var dalamPetikan = false;
        for (var i = 0; i < teks.Length; i++)
        {
            var c = teks[i];
            if (dalamPetikan)
            {
                if (c == '"')
                {
                    if (i + 1 < teks.Length && teks[i + 1] == '"') { sel.Append('"'); i++; }
                    else dalamPetikan = false;
                }
                else sel.Append(c);
            }
            else if (c == '"' && sel.Length == 0) dalamPetikan = true;
            else if (c == pemisah) { baris.Add(sel.ToString()); sel.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < teks.Length && teks[i + 1] == '\n') i++;
                baris.Add(sel.ToString()); sel.Clear();
                jadual.Add([.. baris]); baris.Clear();
            }
            else sel.Append(c);
        }
        if (sel.Length > 0 || baris.Count > 0) { baris.Add(sel.ToString()); jadual.Add([.. baris]); }
        return jadual;
    }
}
