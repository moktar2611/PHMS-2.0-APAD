using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

/// <summary>V0024: bulk CSV import of companies, vehicles and drivers, and the agency refresh of imported drivers.</summary>
public sealed class ImportPukalTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private static string Kp() => "9" + string.Concat(Enumerable.Range(0, 11).Select(_ => Random.Shared.Next(10)));

    private async Task<(HttpStatusCode Status, HasilImport Hasil)> HantarAsync(string jenis, string csv, bool semak, string? sedia = null)
    {
        var url = $"/api/pentadbiran/import/{jenis}?semak={(semak ? "true" : "false")}" + (sedia is null ? "" : $"&sedia={sedia}");
        var res = await Admin().PostAsync(url, new StringContent(csv, Encoding.UTF8, "text/csv"));
        return (res.StatusCode, (await res.Content.ReadFromJsonAsync<HasilImport>())!);
    }

    [Fact]
    public void Csv_dengan_petikan_koma_bertitik_dan_bom()
    {
        var j = ImportPukal.BacaCsv("\uFEFFid,nama\r\nA1,\"Syarikat \"\"Satu\"\", Sdn Bhd\"\r\nA2,\"Baris\ndua\"\n");
        Assert.Equal(3, j.Count);
        Assert.Equal("Syarikat \"Satu\", Sdn Bhd", j[1][1]);
        Assert.Equal("Baris\ndua", j[2][1]);

        var s = ImportPukal.BacaCsv("id;nama\nB1;Nama, dengan koma");
        Assert.Equal(["B1", "Nama, dengan koma"], s[1]);
    }

    [Fact]
    public async Task Fail_dengan_ralat_tidak_menulis_apa_apa()
    {
        var baik = Unik("IM-");
        var csv = $"id,nama,aktif\n{baik},Syarikat Baik,1\n{baik},Berulang,1\nx,N,mungkin\n";

        var (s1, semak) = await HantarAsync("syarikat", csv, semak: true);
        Assert.Equal(HttpStatusCode.OK, s1);
        Assert.False(semak.Dijalankan);
        Assert.Contains(semak.Ralat, r => r.Baris == 3 && r.Medan == "id" && r.Mesej.Contains("berulang"));
        Assert.Contains(semak.Ralat, r => r.Baris == 4 && r.Medan == "id");
        Assert.Contains(semak.Ralat, r => r.Baris == 4 && r.Medan == "nama");
        Assert.Contains(semak.Ralat, r => r.Baris == 4 && r.Medan == "aktif");

        var (s2, import) = await HantarAsync("syarikat", csv, semak: false);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, s2);
        Assert.False(import.Dijalankan);
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        Assert.False(await conn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM teras.syarikat WHERE id = @baik)", new { baik }));

        var (s3, lajur) = await HantarAsync("syarikat", "kod,nama\nA,B\n", semak: true);
        Assert.Equal(HttpStatusCode.OK, s3);
        Assert.Contains(lajur.Ralat, r => r.Baris == 1 && r.Medan == "kod");
        Assert.Contains(lajur.Ralat, r => r.Baris == 1 && r.Medan == "id");
    }

    [Fact]
    public async Task Import_syarikat_kenderaan_dan_pemandu_kemudian_langkau_atau_kemas_kini()
    {
        var sy = Unik("IM-");
        var (s, h) = await HantarAsync("syarikat", $"id,nama,no_lesen\n{sy.ToLowerInvariant()},Import Ekspres Sdn Bhd,L-1\n", semak: false);
        Assert.Equal(HttpStatusCode.OK, s);
        Assert.True(h.Dijalankan);
        Assert.Equal(1, h.Baharu);

        var no1 = Unik("IM");
        var no2 = Unik("IM");
        var kenderaan = $"no_pendaftaran,syarikat_id,mod_kod,kapasiti_penumpang,puspakom_luput,tahun_dibuat\n"
            + $"{no1},{sy},BAS_EKSPRES,44,30/06/2027,2019\n{no2.Insert(2, " ")},{sy},BAS_HENTI,,2027-01-31,\n";
        (s, h) = await HantarAsync("kenderaan", kenderaan, semak: false);
        Assert.True(h.Dijalankan, string.Join("; ", h.Ralat.Select(r => $"{r.Baris} {r.Medan} {r.Mesej}")));
        Assert.Equal(2, h.Baharu);

        // Unknown company and mode are reported per row.
        (s, h) = await HantarAsync("kenderaan", $"no_pendaftaran,syarikat_id,mod_kod\n{Unik("IM")},TIADA-SYK,KAPAL\n", semak: true);
        Assert.Contains(h.Ralat, r => r.Medan == "syarikat_id");
        Assert.Contains(h.Ralat, r => r.Medan == "mod_kod");

        var kp1 = Kp();
        var kp2 = Kp();
        var pemandu = $"no_kp,nama,no_telefon,syarikat_id,status\n{kp1[..6]}-{kp1[6..8]}-{kp1[8..]},Pemandu Satu,0123456789,{sy},AKTIF\n{kp2},Pemandu Dua,,,\n";
        (s, h) = await HantarAsync("pemandu", pemandu, semak: false);
        Assert.True(h.Dijalankan, string.Join("; ", h.Ralat.Select(r => $"{r.Baris} {r.Medan} {r.Mesej}")));
        Assert.Equal(2, h.Baharu);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        Assert.Equal(2, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM teras.kenderaan WHERE syarikat_id = @sy", new { sy }));
        Assert.Equal(2019, await conn.ExecuteScalarAsync<int>("SELECT tahun_dibuat FROM teras.kenderaan WHERE no_pendaftaran = @no1", new { no1 }));
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM pemandu.pemandu WHERE syarikat_id = @sy", new { sy }));
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT count(*) >= 3 FROM tadbir.log_audit WHERE tindakan = 'IMPORT_PUKAL'"));

        // Same file again: skipped by default, updated with KEMASKINI. The IC never appears in plain text.
        (s, h) = await HantarAsync("pemandu", pemandu, semak: true);
        Assert.Equal((0, 2), (h.Baharu, h.Dilangkau));
        (s, h) = await HantarAsync("pemandu", pemandu.Replace("Pemandu Dua", "Pemandu Dua Dikemas Kini"), semak: false, sedia: "KEMASKINI");
        Assert.Equal((0, 2), (h.Baharu, h.DiKemasKini));
        Assert.Equal("Pemandu Dua Dikemas Kini", await conn.ExecuteScalarAsync<string>(
            "SELECT nama FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp2)", new { kp2 }));
        Assert.False(await conn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM pemandu.pemandu WHERE no_kp = @kp1)", new { kp1 }));

        // The agency job picks up drivers never checked.
        using var skop = factory.Services.CreateScope();
        Assert.True(await skop.ServiceProvider.GetRequiredService<PenyegarAgensiBaharu>().JalankanAsync(default) >= 2);
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM pemandu.pemandu WHERE syarikat_id = @sy AND agensi_dicuba_pada IS NULL", new { sy }));
    }

    [Fact]
    public async Task Templat_dan_akses()
    {
        var t = await Admin().GetStringAsync("/api/pentadbiran/import/kenderaan/templat.csv");
        Assert.StartsWith("no_pendaftaran,syarikat_id,mod_kod", t.TrimStart('\uFEFF'));
        var pegawai = factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
        Assert.Equal(HttpStatusCode.Forbidden, (await pegawai.PostAsync("/api/pentadbiran/import/syarikat?semak=true", new StringContent("id,nama\n", Encoding.UTF8, "text/csv"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PostAsync("/api/pentadbiran/import/lain", new StringContent("a\n"))).StatusCode);
    }
}
