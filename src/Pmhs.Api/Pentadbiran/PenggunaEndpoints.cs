using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Pentadbiran;

/// <summary>User and access management (SF-ADM): accounts, RBAC roles, company link, password and 2FA reset.</summary>
public static partial class PenggunaEndpoints
{
    public static RouteGroupBuilder MapPengguna(this RouteGroupBuilder admin)
    {
        admin.MapGet("/pengguna", Senarai);
        admin.MapGet("/pengguna/{id}", Dapatkan);
        admin.MapPost("/pengguna", Cipta);
        admin.MapPut("/pengguna/{id}", KemasKini);
        admin.MapPost("/pengguna/{id}/set-semula-kata-laluan", SetSemulaKataLaluan);
        admin.MapPost("/pengguna/{id}/set-semula-2fa", SetSemula2Fa);
        admin.MapGet("/log-masuk", LogMasuk);
        return admin;
    }

    private static async Task<IResult> Senarai(string? carian, int? halaman, IPengurusanPengguna idp, CancellationToken ct)
    {
        const int saiz = 25;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        var list = await idp.SenaraiAsync(carian, (h - 1) * saiz, saiz + 1, ct);
        return TypedResults.Ok(new { halaman = h, adaSeterusnya = list.Count > saiz, pengguna = list.Take(saiz) });
    }

    private static async Task<IResult> Dapatkan(string id, IPengurusanPengguna idp, CancellationToken ct) =>
        await idp.DapatkanAsync(id, ct) is { } p ? TypedResults.Ok(p) : TypedResults.NotFound();

    private static async Task<IResult> Cipta(PenggunaMasuk masuk, IPengurusanPengguna idp, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var p = Normalkan(masuk);
        var ralat = await SahkanAsync(p, baru: true, db, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        var kataLaluan = JanaKataLaluanSementara();
        string id;
        try
        {
            id = await idp.CiptaAsync(p, kataLaluan, ct);
        }
        catch (PenggunaSudahWujudException e)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["namaPengguna"] = [e.Message] });
        }

        await audit.RekodAsync(TindakanAudit.PenggunaDicipta, p.NamaPengguna,
            new { id, p.Emel, p.SyarikatId, p.Peranan, p.Aktif }, ct);
        // The temporary password is shown once to the administrator and never stored by PMHS.
        return TypedResults.Created($"/api/pentadbiran/pengguna/{id}", new { id, kataLaluanSementara = kataLaluan });
    }

    private static async Task<IResult> KemasKini(string id, PenggunaMasuk masuk, ClaimsPrincipal user,
        IPengurusanPengguna idp, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var sebelum = await idp.DapatkanAsync(id, ct);
        if (sebelum is null) return TypedResults.NotFound();

        // Username cannot change in Keycloak; keep the stored one whatever the client sent.
        var p = Normalkan(masuk) with { NamaPengguna = sebelum.NamaPengguna };
        var ralat = await SahkanAsync(p, baru: false, db, ct);
        if (id == user.FindFirstValue("sub"))
        {
            if (!p.Aktif) ralat["aktif"] = ["Anda tidak boleh menyahaktifkan akaun anda sendiri."];
            if (!p.Peranan.Contains(Peranan.PentadbirSistem))
                ralat["peranan"] = ["Anda tidak boleh membuang peranan pentadbir daripada akaun anda sendiri."];
        }
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        try
        {
            await idp.KemasKiniAsync(id, p, ct);
        }
        catch (PenggunaSudahWujudException e)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["emel"] = [e.Message] });
        }

        await audit.RekodAsync(TindakanAudit.PenggunaDikemasKini, sebelum.NamaPengguna, new
        {
            id,
            sebelum = new { sebelum.Emel, sebelum.NamaPertama, sebelum.NamaAkhir, sebelum.SyarikatId, sebelum.Peranan, sebelum.Aktif },
            selepas = new { p.Emel, p.NamaPertama, p.NamaAkhir, p.SyarikatId, p.Peranan, p.Aktif },
        }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SetSemulaKataLaluan(string id, IPengurusanPengguna idp, JejakAudit audit, CancellationToken ct)
    {
        var p = await idp.DapatkanAsync(id, ct);
        if (p is null) return TypedResults.NotFound();
        var kataLaluan = JanaKataLaluanSementara();
        await idp.SetSemulaKataLaluanAsync(id, kataLaluan, ct);
        await audit.RekodAsync(TindakanAudit.KataLaluanDisetSemula, p.NamaPengguna, new { id }, ct);
        return TypedResults.Ok(new { kataLaluanSementara = kataLaluan });
    }

    private static async Task<IResult> SetSemula2Fa(string id, IPengurusanPengguna idp, JejakAudit audit, CancellationToken ct)
    {
        var p = await idp.DapatkanAsync(id, ct);
        if (p is null) return TypedResults.NotFound();
        await idp.SetSemula2FaAsync(id, ct);
        await audit.RekodAsync(TindakanAudit.DuaFaktorDisetSemula, p.NamaPengguna, new { id }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> LogMasuk(int? halaman, IPengurusanPengguna idp, CancellationToken ct)
    {
        const int saiz = 50;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        var list = await idp.PeristiwaLogMasukAsync((h - 1) * saiz, saiz + 1, ct);
        return TypedResults.Ok(new { halaman = h, adaSeterusnya = list.Count > saiz, peristiwa = list.Take(saiz) });
    }

    internal static PenggunaMasuk Normalkan(PenggunaMasuk p) => new(
        (p.NamaPengguna ?? "").Trim().ToLowerInvariant(),
        (p.NamaPertama ?? "").Trim(),
        (p.NamaAkhir ?? "").Trim(),
        (p.Emel ?? "").Trim().ToLowerInvariant(),
        RujukanEndpoints.Kosong(p.SyarikatId)?.ToUpperInvariant(),
        (p.Peranan ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        p.Aktif);

    internal static Dictionary<string, string[]> Sahkan(PenggunaMasuk p, bool baru)
    {
        var ralat = new Dictionary<string, string[]>();
        if (baru && !NamaPenggunaSah().IsMatch(p.NamaPengguna))
            ralat["namaPengguna"] = ["Nama pengguna mesti 3 hingga 50 aksara: huruf kecil, nombor, titik, sempang atau garis bawah."];
        if (p.NamaPertama.Length is < 1 or > 100) ralat["namaPertama"] = ["Nama pertama wajib diisi (maksimum 100 aksara)."];
        if (p.NamaAkhir.Length > 100) ralat["namaAkhir"] = ["Nama akhir maksimum 100 aksara."];
        if (!EmelSah(p.Emel)) ralat["emel"] = ["Alamat emel tidak sah."];

        if (p.Peranan.Length == 0)
        {
            ralat["peranan"] = ["Pilih sekurang-kurangnya satu peranan."];
        }
        else if (p.Peranan.FirstOrDefault(r => !Peranan.BolehDiurusPentadbir.Contains(r)) is { } salah)
        {
            ralat["peranan"] = [$"Peranan {salah} tidak boleh diberikan melalui PMHS."];
        }
        else if (p.Peranan.Contains(Peranan.PengendaliSyarikat) && p.Peranan.Any(Peranan.CapaianSemuaSyarikat.Contains))
        {
            // An operator user with an officer role would see every company's data.
            ralat["peranan"] = ["Peranan pengendali syarikat tidak boleh digabungkan dengan peranan pegawai APAD."];
        }

        if (p.Peranan.Contains(Peranan.Pemandu) && p.Peranan.Length > 1)
        {
            // A driver account only ever opens the driver app; officer or operator rights on it would be a back door.
            ralat["peranan"] = ["Peranan pemandu tidak boleh digabungkan dengan peranan lain."];
        }
        if (baru && p.Peranan.Contains(Peranan.Pemandu) && !NoKpSah().IsMatch(p.NamaPengguna))
        {
            ralat["namaPengguna"] = ["Nama pengguna akaun pemandu mesti No. KP pemandu (12 digit tanpa sempang)."];
        }

        if (p.Peranan.Contains(Peranan.PengendaliSyarikat))
        {
            if (p.SyarikatId is null) ralat["syarikatId"] = ["Pengguna syarikat mesti dikaitkan dengan satu syarikat."];
        }
        else if (p.SyarikatId is not null)
        {
            ralat["syarikatId"] = ["Hanya pengguna dengan peranan pengendali syarikat boleh dikaitkan dengan syarikat."];
        }
        return ralat;
    }

    private static async Task<Dictionary<string, string[]>> SahkanAsync(PenggunaMasuk p, bool baru, NpgsqlDataSource db, CancellationToken ct)
    {
        var ralat = Sahkan(p, baru);
        if (p.Peranan.Contains(Peranan.Pemandu) && !ralat.ContainsKey("namaPengguna"))
        {
            await using var c = await db.OpenConnectionAsync(ct);
            var ada = await c.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@NamaPengguna))", new { p.NamaPengguna }, cancellationToken: ct));
            if (!ada) ralat["namaPengguna"] = [$"Tiada pemandu dengan No. KP {p.NamaPengguna} dalam Pangkalan Data Pemandu. Daftarkan pemandu dahulu."];
        }
        if (p.SyarikatId is not null && !ralat.ContainsKey("syarikatId"))
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var aktif = await conn.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
                "SELECT aktif FROM teras.syarikat WHERE id = @SyarikatId", new { p.SyarikatId }, cancellationToken: ct));
            if (aktif is null) ralat["syarikatId"] = [$"Syarikat {p.SyarikatId} tidak wujud. Daftarkan syarikat dahulu."];
            else if (aktif == false) ralat["syarikatId"] = [$"Syarikat {p.SyarikatId} tidak aktif."];
        }
        return ralat;
    }

    private static bool EmelSah(string emel) =>
        emel.Length <= 254 && MailAddress.TryCreate(emel, out var a) && a.Address == emel && emel.Contains('.', StringComparison.Ordinal);

    /// <summary>16 characters that satisfy the realm password policy (upper, lower, digit, special, length 12+).</summary>
    internal static string JanaKataLaluanSementara()
    {
        const string besar = "ABCDEFGHJKLMNPQRSTUVWXYZ", kecil = "abcdefghijkmnpqrstuvwxyz", digit = "23456789", khas = "!#$%*+-=?@";
        const string semua = besar + kecil + digit + khas;
        var c = new char[16];
        c[0] = besar[RandomNumberGenerator.GetInt32(besar.Length)];
        c[1] = kecil[RandomNumberGenerator.GetInt32(kecil.Length)];
        c[2] = digit[RandomNumberGenerator.GetInt32(digit.Length)];
        c[3] = khas[RandomNumberGenerator.GetInt32(khas.Length)];
        for (var i = 4; i < c.Length; i++) c[i] = semua[RandomNumberGenerator.GetInt32(semua.Length)];
        RandomNumberGenerator.Shuffle(c.AsSpan());
        return new string(c);
    }

    [GeneratedRegex("^[0-9]{12}$")]
    private static partial Regex NoKpSah();

    [GeneratedRegex("^[a-z0-9._-]{3,50}$")]
    private static partial Regex NamaPenggunaSah();
}
