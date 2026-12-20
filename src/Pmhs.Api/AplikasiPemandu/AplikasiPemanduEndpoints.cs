using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.AplikasiPemandu;

public sealed record PemanduApl(Guid Id, string NoKp, string Nama, string? SyarikatId, string? NamaSyarikat, string Status);

public sealed record ProfilApl(string Nama, string NoKpBertopeng, string Status, string? SyarikatId, string? NamaSyarikat, StatusLesen? Psv,
    StatusLesen? Gdl, int Skor, string KategoriRisiko, string? NoPendaftaran, string? ModKenderaan, int JumlahMata, int MataBulanIni,
    bool SemakanKenderaanLulus, bool SemakanPemanduLulus, int MesejBelumDibaca);

public sealed record TugasanBas(long Id, string KodLaluan, string NamaLaluan, string? NoPendaftaran, DateTimeOffset RancangBertolak,
    DateTimeOffset RancangTiba, string Status, int? LewatBertolakSaat, string HentianPertama, string HentianAkhir);

public sealed record TugasanBarangan(long Id, string NoRujukan, string NoPendaftaran, string JenisMuatan, string AsalNama, string DestinasiNama,
    double DestinasiLat, double DestinasiLon, DateTimeOffset? RancangBertolak, DateTimeOffset? Eta, string Status);

public sealed record Tugasan(DateOnly Tarikh, IReadOnlyList<TugasanBas> Bas, IReadOnlyList<TugasanBarangan> Barangan);

public sealed record ItemSemakan(string Kod, bool Ok, string? Catatan = null);

public sealed record SemakanMasuk(Guid UuidKlien, string Jenis, DateTimeOffset MasaKlien, IReadOnlyList<ItemSemakan> Item, string TandatanganPng,
    string? NoPendaftaran = null, double? Latitud = null, double? Longitud = null);

public sealed record SemakanRingkas(long Id, string Jenis, DateOnly Tarikh, DateTimeOffset MasaKlien, string? NoPendaftaran, bool Lulus,
    string ItemJson, string CincangSha256, DateTimeOffset DiterimaPada);

public sealed record SosMasuk(Guid UuidKlien, DateTimeOffset MasaKlien, double? Latitud = null, double? Longitud = null, string? Catatan = null);

public sealed record MesejMasuk(Guid UuidKlien, string Isi);

public sealed record Mesej(long Id, string Arah, string Pihak, string Pengirim, string Isi, DateTimeOffset Masa, DateTimeOffset? DibacaPada);

public sealed record Kemudahan(int Id, string Nama, string Kategori, string NamaKategori, double Latitud, double Longitud, string? Alamat, int JarakM);

public sealed record MataRekod(DateOnly Tarikh, string Sebab, string NamaSebab, int Mata, string? Butiran);

/// <summary>
/// Driver app API v1 (SF-MOB, proposal s.8.5) for the Flutter app. The driver signs in through Keycloak (same realm, 2FA) with
/// role "pemandu"; the account's username is the driver's IC number, which links it to pemandu.pemandu (GUESS: APAD to confirm the
/// login identifier). Every write carries a client UUID so the app's offline queue can resend without duplicates.
/// </summary>
public static class AplikasiPemanduEndpoints
{
    public static IEndpointRouteBuilder MapAplikasiPemandu(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/aplikasi-pemandu/v1").WithTags("Aplikasi pemandu v1").RequireAuthorization(Polisi.AplikasiPemandu);
        g.MapGet("/saya", Saya);
        g.MapGet("/tetapan", TetapanApl);
        g.MapGet("/tugasan", TugasanSaya);
        g.MapGet("/semakan/item", ItemSemakanAktif);
        g.MapGet("/semakan", SejarahSemakan);
        g.MapPost("/semakan", HantarSemakan);
        g.MapPost("/sos", HantarSos);
        g.MapGet("/mesej", MesejSaya);
        g.MapPost("/mesej", HantarMesej);
        g.MapPost("/mesej/dibaca", TandaDibaca);
        g.MapGet("/kemudahan", KemudahanBerdekatan);
        g.MapGet("/ganjaran", Ganjaran);
        return app;
    }

    /// <summary>The signed-in driver, or null when the account is not linked to an active driver record.</summary>
    internal static async Task<PemanduApl?> PemanduAsync(NpgsqlConnection conn, ClaimsPrincipal user, CancellationToken ct)
    {
        var noKp = user.Identity?.Name;
        if (noKp is null || noKp.Length != 12 || !noKp.All(char.IsAsciiDigit)) return null;
        return await conn.QuerySingleOrDefaultAsync<PemanduApl>(new CommandDefinition("""
            SELECT d.id AS Id, pemandu.kp_buka(d.no_kp_sulit) AS NoKp, d.nama AS Nama, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, d.status AS Status
            FROM pemandu.pemandu d LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id WHERE d.no_kp_indeks = pemandu.kp_indeks(@noKp)
            """, new { noKp }, cancellationToken: ct));
    }

    private static IResult TiadaPautan() => TypedResults.Problem(
        "Akaun ini tidak dikaitkan dengan rekod pemandu dalam Pangkalan Data Pemandu. Hubungi pengendali anda.", statusCode: 403);

    /// <summary>The vehicle the driver is assigned to now (pemandu.penugasan).</summary>
    private static Task<(string No, string Mod)?> KenderaanAsync(NpgsqlConnection conn, Guid id, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<(string No, string Mod)?>(new CommandDefinition("""
            SELECT t.no_pendaftaran, k.mod_kod FROM pemandu.penugasan t JOIN teras.kenderaan k ON k.no_pendaftaran = t.no_pendaftaran
            WHERE t.pemandu_id = @id AND t.tamat IS NULL
            """, new { id }, cancellationToken: ct));

    private static async Task<IResult> Saya(ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var lesen = await RepositoriPemandu.LesenAsync(conn, d.Id, ct);
        var prestasi = await repo.PrestasiAsync(conn, d.Id, p, ct);
        var k = await KenderaanAsync(conn, d.Id, ct);
        var hari = PenilaiOperasi.TarikhTempatan(jam.GetUtcNow());
        var r = await conn.QuerySingleAsync<(int Jumlah, int Bulan, bool Kenderaan, bool Pemandu, int Belum)>(new CommandDefinition("""
            SELECT COALESCE((SELECT sum(mata) FROM apl.mata_ganjaran WHERE pemandu_id = @id), 0)::int,
                   COALESCE((SELECT sum(mata) FROM apl.mata_ganjaran WHERE pemandu_id = @id AND tarikh >= date_trunc('month', @hari::date)), 0)::int,
                   EXISTS (SELECT 1 FROM apl.semakan_harian WHERE pemandu_id = @id AND tarikh = @hari AND jenis = 'KENDERAAN' AND lulus),
                   EXISTS (SELECT 1 FROM apl.semakan_harian WHERE pemandu_id = @id AND tarikh = @hari AND jenis = 'PEMANDU' AND lulus),
                   (SELECT count(*)::int FROM apl.mesej WHERE pemandu_id = @id AND arah = 'KE_PEMANDU' AND dibaca_pada IS NULL)
            """, new { id = d.Id, hari }, cancellationToken: ct));
        return TypedResults.Ok(new ProfilApl(d.Nama, RepositoriPemandu.TopengKp(d.NoKp), d.Status, d.SyarikatId, d.NamaSyarikat,
            RepositoriPemandu.TerbaikJenis(lesen, "PSV"), RepositoriPemandu.TerbaikJenis(lesen, "GDL"), prestasi.Skor, prestasi.KategoriRisiko,
            k?.No, k?.Mod, r.Jumlah, r.Bulan, r.Kenderaan, r.Pemandu, r.Belum));
    }

    /// <summary>Settings the app needs offline (all admin-editable).</summary>
    private static async Task<IResult> TetapanApl(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        return TypedResults.Ok(new
        {
            jamMaksLuarTalian = t.Integer("apl.jam_maks_luar_talian", 72),
            saizMaksTandatanganKb = t.Integer("apl.saiz_maks_tandatangan_kb", 200),
            radiusKemudahanM = t.Integer("apl.radius_kemudahan_m", 5000),
            selangMuatSemulaSaat = t.Integer(KunciParameter.SelangMuatSemulaSaat, 30),
        });
    }

    private static async Task<IResult> TugasanSaya(DateOnly? tarikh, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var hari = tarikh ?? PenilaiOperasi.TarikhTempatan(jam.GetUtcNow());
        var k = await KenderaanAsync(conn, d.Id, ct);
        // Trips given to this driver, plus unassigned trips on the vehicle they drive now (BOP default vehicle).
        var bas = await conn.QueryAsync<TugasanBas>(new CommandDefinition("""
            SELECT p.id AS Id, l.kod AS KodLaluan, l.nama AS NamaLaluan, p.no_pendaftaran AS NoPendaftaran, p.rancang_bertolak AS RancangBertolak,
                   p.rancang_tiba AS RancangTiba, p.status AS Status, p.lewat_bertolak_saat AS LewatBertolakSaat,
                   (SELECT h.nama FROM bas.perjalanan_hentian ph JOIN bas.hentian h ON h.id = ph.hentian_id WHERE ph.perjalanan_id = p.id ORDER BY ph.urutan LIMIT 1) AS HentianPertama,
                   (SELECT h.nama FROM bas.perjalanan_hentian ph JOIN bas.hentian h ON h.id = ph.hentian_id WHERE ph.perjalanan_id = p.id ORDER BY ph.urutan DESC LIMIT 1) AS HentianAkhir
            FROM bas.perjalanan p JOIN bas.laluan l ON l.id = p.laluan_id
            WHERE p.tarikh = @hari AND (p.pemandu_id = @id OR (p.pemandu_id IS NULL AND p.no_pendaftaran = @no))
            ORDER BY p.rancang_bertolak
            """, new { hari, id = d.Id, no = k?.No }, cancellationToken: ct));
        var brg = await conn.QueryAsync<TugasanBarangan>(new CommandDefinition("""
            SELECT id AS Id, no_rujukan AS NoRujukan, no_pendaftaran AS NoPendaftaran, jenis_muatan AS JenisMuatan, asal_nama AS AsalNama,
                   destinasi_nama AS DestinasiNama, ST_Y(destinasi_lokasi::geometry) AS DestinasiLat, ST_X(destinasi_lokasi::geometry) AS DestinasiLon,
                   rancang_bertolak AS RancangBertolak, COALESCE(eta_semasa, eta_rancang) AS Eta, status AS Status
            FROM barangan.penghantaran
            WHERE (pemandu_id = @id OR (pemandu_id IS NULL AND no_pendaftaran = @no))
              AND (status IN ('DIRANCANG', 'DALAM_PERJALANAN')
                   OR (COALESCE(rancang_bertolak, dicipta_pada) AT TIME ZONE 'Asia/Kuala_Lumpur')::date = @hari)
            ORDER BY rancang_bertolak NULLS LAST LIMIT 50
            """, new { hari, id = d.Id, no = k?.No }, cancellationToken: ct));
        return TypedResults.Ok(new Tugasan(hari, bas.ToList(), brg.ToList()));
    }

    private static async Task<(IReadOnlyList<ItemKod> Kenderaan, IReadOnlyList<ItemKod> Pemandu)> SenaraiItemAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await KodRujukanEndpoints.SenaraiAsync(conn, "item_semakan_kenderaan", true, ct), await KodRujukanEndpoints.SenaraiAsync(conn, "item_semakan_pemandu", true, ct));

    private static async Task<IResult> ItemSemakanAktif(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var (k, p) = await SenaraiItemAsync(conn, ct);
        return TypedResults.Ok(new { kenderaan = k.Select(x => new { x.Kod, x.Nama }), pemandu = p.Select(x => new { x.Kod, x.Nama }) });
    }

    private static async Task<IResult> SejarahSemakan(int? hari, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        return TypedResults.Ok(await conn.QueryAsync<SemakanRingkas>(new CommandDefinition(PilihSemakan + """
             WHERE pemandu_id = @id AND tarikh > (now() AT TIME ZONE 'Asia/Kuala_Lumpur')::date - @hari ORDER BY masa_klien DESC LIMIT 100
            """, new { id = d.Id, hari = Math.Clamp(hari ?? 7, 1, 90) }, cancellationToken: ct)));
    }

    internal const string PilihSemakan = """
        SELECT id AS Id, jenis AS Jenis, tarikh AS Tarikh, masa_klien AS MasaKlien, no_pendaftaran AS NoPendaftaran, lulus AS Lulus,
               item::text AS ItemJson, cincang_sha256 AS CincangSha256, diterima_pada AS DiterimaPada
        FROM apl.semakan_harian
        """;

    /// <summary>
    /// Daily checklist with handwritten signature (s.8.5 iii and vi). Every active item of the list must be answered. The signature
    /// PNG and a SHA-256 hash over the signed content are stored, so a later change to the stored answers is detectable. GUESS: no
    /// PKI certificate per driver; APAD to confirm whether a digital certificate (e.g. MyDigital ID) is required.
    /// </summary>
    private static async Task<IResult> HantarSemakan(SemakanMasuk s, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();

        var sedia = await conn.QuerySingleOrDefaultAsync<(long Id, bool Lulus, string Cincang)?>(new CommandDefinition(
            "SELECT id, lulus, cincang_sha256 FROM apl.semakan_harian WHERE uuid_klien = @UuidKlien", new { s.UuidKlien }, cancellationToken: ct));
        if (sedia is { } x) return TypedResults.Ok(new { id = x.Id, lulus = x.Lulus, cincangSha256 = x.Cincang, ulangan = true });

        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var kini = jam.GetUtcNow();
        var ralat = new Dictionary<string, string[]>();
        if (s.UuidKlien == Guid.Empty) ralat["uuidKlien"] = ["uuidKlien wajib."];
        if (s.Jenis is not ("KENDERAAN" or "PEMANDU")) ralat["jenis"] = ["Jenis mesti KENDERAAN atau PEMANDU."];
        SahkanMasaKlien(s.MasaKlien, kini, t, ralat);
        var (ik, ip) = await SenaraiItemAsync(conn, ct);
        var senarai = s.Jenis == "KENDERAAN" ? ik : ip;
        var dijawab = (s.Item ?? []).GroupBy(i => i.Kod).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var tertinggal = senarai.Where(i => !dijawab.ContainsKey(i.Kod)).Select(i => i.Nama).ToList();
        if (tertinggal.Count > 0) ralat["item"] = [$"Item belum dijawab: {string.Join(", ", tertinggal)}."];
        if ((s.Item ?? []).Any(i => i.Catatan?.Length > 300)) ralat["item"] = ["Catatan item maksimum 300 aksara."];

        byte[] png = [];
        try { png = Convert.FromBase64String(s.TandatanganPng ?? ""); } catch (FormatException) { }
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            ralat["tandatanganPng"] = ["Tandatangan mesti imej PNG."];
        else if (png.Length > t.Integer("apl.saiz_maks_tandatangan_kb", 200) * 1024)
            ralat["tandatanganPng"] = ["Imej tandatangan terlalu besar."];

        string? no = null;
        if (s.Jenis == "KENDERAAN")
        {
            no = s.NoPendaftaran is { Length: > 0 } n ? RujukanEndpoints.NormalkanNoPendaftaran(n) : (await KenderaanAsync(conn, d.Id, ct))?.No;
            if (no is null) ralat["noPendaftaran"] = ["Tiada kenderaan ditugaskan kepada anda. Masukkan no. pendaftaran kenderaan."];
            else if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM teras.kenderaan WHERE no_pendaftaran = @no)",
                         new { no }, cancellationToken: ct)))
                ralat["noPendaftaran"] = [$"Kenderaan {no} tidak berdaftar."];
        }
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        var item = senarai.Select(i => new { kod = i.Kod, nama = i.Nama, ok = dijawab[i.Kod].Ok, catatan = Kosong(dijawab[i.Kod].Catatan) }).ToList();
        var lulus = item.All(i => i.ok);
        var tarikh = PenilaiOperasi.TarikhTempatan(s.MasaKlien);
        var itemJson = JsonSerializer.Serialize(item, JsonSerializerOptions.Web);
        var cincang = Cincang(d.Id, s.Jenis, no, s.MasaKlien, itemJson, png);

        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO apl.semakan_harian (uuid_klien, pemandu_id, syarikat_id, no_pendaftaran, jenis, tarikh, masa_klien, item, lulus,
                                            tandatangan_png, cincang_sha256, lokasi)
            VALUES (@UuidKlien, @pemandu, @syarikat, @no, @Jenis, @tarikh, @masa, @itemJson::jsonb, @lulus, @png, @cincang,
                    CASE WHEN @lat::float8 IS NULL OR @lon::float8 IS NULL THEN NULL ELSE ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography END)
            ON CONFLICT (uuid_klien) DO NOTHING RETURNING id
            """, new
        {
            s.UuidKlien,
            pemandu = d.Id,
            syarikat = d.SyarikatId,
            no,
            s.Jenis,
            tarikh,
            masa = s.MasaKlien.UtcDateTime,
            itemJson,
            lulus,
            png,
            cincang,
            lat = s.Latitud,
            lon = s.Longitud,
        }, tx, cancellationToken: ct));
        if (id is null)
        {
            await tx.RollbackAsync(ct);
            return TypedResults.Ok(new { ulangan = true });
        }

        // A failed vehicle check warns the operator (and APAD) on the dashboard.
        if (!lulus && s.Jenis == "KENDERAAN" && no is not null && t.Ya("apl.amaran_semakan_gagal", true))
        {
            var syarikatKenderaan = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
                "SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @no", new { no }, tx, cancellationToken: ct));
            var gagal = item.Where(i => !i.ok).Select(i => i.nama).ToList();
            await SimpanAmaranAsync(conn, tx, no, syarikatKenderaan!, s.MasaKlien, JenisAmaran2.SemakanKenderaanGagal,
                Tahap(t.Integer("apl.tahap_semakan_gagal", 2)), $"Senarai semak harian tidak lulus ({d.Nama}): {string.Join(", ", gagal)}",
                s.Latitud, s.Longitud, new { semakanId = id, pemandu = d.Nama, item = gagal }, $"SEMAKAN:{id}", null, ct);
        }

        // Points for completing both checklists today, once per day.
        if (lulus)
        {
            var keduanya = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(DISTINCT jenis)::int FROM apl.semakan_harian WHERE pemandu_id = @p AND tarikh = @tarikh AND lulus
                """, new { p = d.Id, tarikh }, tx, cancellationToken: ct));
            var mata = t.Integer("apl.mata_semakan_lengkap", 5);
            if (keduanya == 2 && mata > 0)
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO apl.mata_ganjaran (pemandu_id, tarikh, sebab, mata) VALUES (@p, @tarikh, 'SEMAKAN_LENGKAP', @mata)
                    ON CONFLICT DO NOTHING
                    """, new { p = d.Id, tarikh, mata }, tx, cancellationToken: ct));
            }
        }
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/aplikasi-pemandu/v1/semakan/{id}", new { id, lulus, cincangSha256 = cincang, ulangan = false });
    }

    /// <summary>Alert raised by the driver app (sumber APLIKASI). Location is optional: a phone may have no GPS fix.</summary>
    internal static Task<long?> SimpanAmaranAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string no, string syarikat, DateTimeOffset masa,
        string jenis, string tahap, string mesej, double? lat, double? lon, object? butiran, string rujukan, long? rakaman, CancellationToken ct) =>
        conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej, lokasi, sumber, rujukan_sumber, butiran, rakaman_id)
            VALUES (@masa, @no, @syarikat, @jenis, @tahap, @mesej,
                    CASE WHEN @lat::float8 IS NULL OR @lon::float8 IS NULL THEN NULL ELSE ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography END,
                    'APLIKASI', @rujukan, @butiran::jsonb, @rakaman)
            ON CONFLICT (sumber, rujukan_sumber) WHERE rujukan_sumber IS NOT NULL DO NOTHING
            RETURNING id
            """, new
        {
            masa = masa.UtcDateTime,
            no,
            syarikat,
            jenis,
            tahap,
            mesej,
            lat,
            lon,
            rujukan,
            rakaman,
            butiran = butiran is null ? null : JsonSerializer.Serialize(butiran, JsonSerializerOptions.Web),
        }, tx, cancellationToken: ct));

    internal static string Tahap(int n) => n switch { 1 => "RENDAH", 3 => "TINGGI", 4 => "KRITIKAL", _ => "SEDERHANA" };

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void SahkanMasaKlien(DateTimeOffset masa, DateTimeOffset kini, Tetapan t, Dictionary<string, string[]> ralat)
    {
        if (masa > kini.AddMinutes(5)) ralat["masaKlien"] = ["Masa pada telefon terkehadapan. Semak tetapan tarikh dan masa telefon."];
        else if (masa < kini.AddHours(-t.Integer("apl.jam_maks_luar_talian", 72)))
            ralat["masaKlien"] = ["Rekod luar talian ini terlalu lama untuk diterima."];
    }

    /// <summary>SHA-256 over the driver, type, vehicle, signing time, answers and signature image.</summary>
    public static string Cincang(Guid pemandu, string jenis, string? no, DateTimeOffset masa, string itemJson, byte[] png)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.UTF8.GetBytes($"{pemandu:D}|{jenis}|{no}|{masa.UtcDateTime:O}|{itemJson}|"));
        h.AppendData(png);
        return Convert.ToHexStringLower(h.GetHashAndReset());
    }

    /// <summary>
    /// Emergency button (s.8.5 vii): a critical SOS alert on the dashboard and a crash recording for accident reconstruction, on the
    /// vehicle the driver is assigned to. Never rejected for content; with no vehicle the SOS is still stored and listed to the operator.
    /// </summary>
    private static async Task<IResult> HantarSos(SosMasuk s, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        if (s.UuidKlien == Guid.Empty) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["uuidKlien"] = ["uuidKlien wajib."] });
        var sedia = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT id FROM apl.sos WHERE uuid_klien = @UuidKlien",
            new { s.UuidKlien }, cancellationToken: ct));
        if (sedia is { } x) return TypedResults.Ok(new { id = x, ulangan = true });

        var kini = jam.GetUtcNow();
        // A clock far off still raises the alarm, at the server's time.
        var masa = s.MasaKlien > kini.AddMinutes(5) || s.MasaKlien < kini.AddDays(-3) ? kini : s.MasaKlien;
        double? lat = s.Latitud is >= -90 and <= 90 ? s.Latitud : null, lon = s.Longitud is >= -180 and <= 180 ? s.Longitud : null;
        var k = await KenderaanAsync(conn, d.Id, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        long? amaran = null, rakaman = null;
        if (k is { } v)
        {
            var syarikat = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @No",
                new { v.No }, tx, cancellationToken: ct));
            rakaman = await PemprosesTelematik.BukaRakamanAsync(conn, tx, v.No, syarikat!, masa, "APLIKASI", "APLIKASI", s.UuidKlien.ToString(),
                lat, lon, "SOS aplikasi pemandu" + (Kosong(s.Catatan) is { } c ? ": " + c : ""), user.Identity!.Name!, ct);
            amaran = await SimpanAmaranAsync(conn, tx, v.No, syarikat!, masa, JenisAmaran.Sos, "KRITIKAL",
                $"SOS daripada pemandu {d.Nama}" + (Kosong(s.Catatan) is { } c2 ? $": {c2}" : ""), lat, lon,
                new { pemandu = d.Nama, sumber = "aplikasi" }, $"SOS:{s.UuidKlien}", rakaman, ct);
        }
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO apl.sos (uuid_klien, pemandu_id, syarikat_id, no_pendaftaran, masa_klien, lokasi, catatan, amaran_id, rakaman_id)
            VALUES (@UuidKlien, @p, @syarikat, @no, @masa,
                    CASE WHEN @lat::float8 IS NULL OR @lon::float8 IS NULL THEN NULL ELSE ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography END,
                    @catatan, @amaran, @rakaman)
            RETURNING id
            """, new
        {
            s.UuidKlien,
            p = d.Id,
            syarikat = d.SyarikatId,
            no = k?.No,
            masa = masa.UtcDateTime,
            lat,
            lon,
            catatan = Kosong(s.Catatan) is { } cc ? cc[..Math.Min(cc.Length, 500)] : null,
            amaran,
            rakaman,
        }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/aplikasi-pemandu/v1/sos/{id}", new { id, amaranId = amaran, rakamanId = rakaman, ulangan = false });
    }

    private const string PilihMesej = """
        SELECT id AS Id, arah AS Arah, pihak AS Pihak, pengirim AS Pengirim, isi AS Isi, masa AS Masa, dibaca_pada AS DibacaPada FROM apl.mesej
        """;

    private static async Task<IResult> MesejSaya(long? selepas, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var senarai = await conn.QueryAsync<Mesej>(new CommandDefinition(PilihMesej + """
             WHERE pemandu_id = @id AND id > @selepas ORDER BY id DESC LIMIT 100
            """, new { id = d.Id, selepas = selepas ?? 0 }, cancellationToken: ct));
        return TypedResults.Ok(senarai.Reverse());
    }

    private static async Task<IResult> HantarMesej(MesejMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var isi = (m.Isi ?? "").Trim();
        if (m.UuidKlien == Guid.Empty || isi.Length is < 1 or > 1000)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["isi"] = ["Mesej mesti 1 hingga 1000 aksara."] });
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO apl.mesej (uuid_klien, pemandu_id, syarikat_id, arah, pengirim, pihak, isi)
            VALUES (@UuidKlien, @p, @s, 'DARI_PEMANDU', @oleh, 'PEMANDU', @isi)
            ON CONFLICT (uuid_klien) DO NOTHING RETURNING id
            """, new { m.UuidKlien, p = d.Id, s = d.SyarikatId, oleh = d.Nama, isi }, cancellationToken: ct));
        id ??= await conn.ExecuteScalarAsync<long>(new CommandDefinition("SELECT id FROM apl.mesej WHERE uuid_klien = @UuidKlien",
            new { m.UuidKlien }, cancellationToken: ct));
        return TypedResults.Ok(new { id });
    }

    private static async Task<IResult> TandaDibaca(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE apl.mesej SET dibaca_pada = now() WHERE pemandu_id = @id AND arah = 'KE_PEMANDU' AND dibaca_pada IS NULL", new { id = d.Id },
            cancellationToken: ct));
        return TypedResults.Ok(new { dikemasKini = n });
    }

    /// <summary>Facilities near the driver (R&R, fuel, food; code list kategori_poi_pemandu) and restricted zones for their vehicle mode.</summary>
    private static async Task<IResult> KemudahanBerdekatan(double? lat, double? lon, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (lat is not { } la || lon is not { } lo || la is < -90 or > 90 || lo is < -180 or > 180)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["lat"] = ["Berikan lat dan lon yang sah."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var radius = t.Integer("apl.radius_kemudahan_m", 5000);
        var mod = (await KenderaanAsync(conn, d.Id, ct))?.Mod;
        var kemudahan = await conn.QueryAsync<Kemudahan>(new CommandDefinition("""
            SELECT p.id AS Id, p.nama AS Nama, p.kategori AS Kategori, k.nama AS NamaKategori, ST_Y(p.lokasi::geometry) AS Latitud,
                   ST_X(p.lokasi::geometry) AS Longitud, p.alamat AS Alamat,
                   round(ST_Distance(p.lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography))::int AS JarakM
            FROM jp.poi p JOIN tadbir.senarai_kod k ON k.kategori = 'kategori_poi_pemandu' AND k.kod = p.kategori AND k.aktif
            WHERE p.aktif AND ST_DWithin(p.lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography, @radius)
            ORDER BY JarakM LIMIT 50
            """, new { la, lo, radius }, cancellationToken: ct));
        var zon = await conn.QueryAsync<(int Id, string Nama, string Geo)>(new CommandDefinition("""
            SELECT id, nama, ST_AsGeoJSON(sempadan, 6) FROM telematik.zon_geofence
            WHERE aktif AND jenis = 'LARANGAN' AND (mod_kod IS NULL OR @mod::text IS NULL OR @mod = ANY (mod_kod))
              AND ST_DWithin(sempadan::geography, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography, @radius)
            LIMIT 50
            """, new { la, lo, radius, mod }, cancellationToken: ct));
        return TypedResults.Ok(new
        {
            kemudahan,
            zonLarangan = new
            {
                type = "FeatureCollection",
                features = zon.Select(z => new { type = "Feature", properties = new { z.Id, z.Nama }, geometry = JsonDocument.Parse(z.Geo).RootElement }),
            },
        });
    }

    private static async Task<IResult> Ganjaran(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await PemanduAsync(conn, user, ct);
        if (d is null) return TiadaPautan();
        var rekod = (await conn.QueryAsync<MataRekod>(new CommandDefinition("""
            SELECT m.tarikh AS Tarikh, m.sebab AS Sebab, COALESCE(k.nama, m.sebab) AS NamaSebab, m.mata AS Mata, m.butiran AS Butiran
            FROM apl.mata_ganjaran m LEFT JOIN tadbir.senarai_kod k ON k.kategori = 'sebab_mata_ganjaran' AND k.kod = m.sebab
            WHERE m.pemandu_id = @id ORDER BY m.tarikh DESC, m.id DESC LIMIT 100
            """, new { id = d.Id }, cancellationToken: ct))).ToList();
        var jumlah = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COALESCE(sum(mata), 0)::int FROM apl.mata_ganjaran WHERE pemandu_id = @id", new { id = d.Id }, cancellationToken: ct));
        return TypedResults.Ok(new { jumlah, rekod });
    }
}

/// <summary>Alert types raised from the driver app (labels in Senarai kod, jenis_amaran).</summary>
public static class JenisAmaran2
{
    public const string SemakanKenderaanGagal = "SEMAKAN_KENDERAAN_GAGAL";
    public const string TanpaSemakanHarian = "TANPA_SEMAKAN_HARIAN";
}
