using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

/// <summary>V0025: weekly summary notifications and the data quality report.</summary>
public sealed class RingkasanKualitiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly TimeSpan Myt = TimeSpan.FromHours(8);

    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<(string Syarikat, string No)> SyarikatSenyapAsync()
    {
        var s = Unik("RK-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(s, "Syarikat Ringkasan", null))).StatusCode);
        var no = Unik("RK");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, s, "BAS_HENTI", null))).StatusCode);
        return (s, RujukanEndpoints.NormalkanNoPendaftaran(no));
    }

    [Fact]
    public async Task Ringkasan_mingguan_dihantar_sekali_pada_hari_dan_jam_yang_ditetapkan()
    {
        var (s, no) = await SyarikatSenyapAsync();
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.ExecuteAsync("""
            INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej)
            VALUES (now() - interval '30 hours', @no, @s, 'LAJU', 'KRITIKAL', 'ujian ringkasan')
            """, new { no, s });

        var penjana = factory.Services.GetRequiredService<PenjanaRingkasan>();
        // Default schedule: Monday from 08:00 Malaysia time. 21 Dec 2026 is a Monday.
        Assert.Equal(0, await penjana.JalankanAsync(new DateTimeOffset(2026, 12, 21, 7, 0, 0, Myt), false, default));
        Assert.Equal(0, await penjana.JalankanAsync(new DateTimeOffset(2026, 12, 22, 9, 0, 0, Myt), false, default));

        var kini = DateTimeOffset.UtcNow;
        // The background job may already have sent this week's officer summary (the test can run on a Monday morning),
        // so check the rows rather than the count of this call.
        await penjana.JalankanAsync(kini, true, default);
        Assert.Equal(0, await penjana.JalankanAsync(kini, true, default)); // same week: no second copy

        var isi = await conn.QuerySingleAsync<string>(
            "SELECT isi FROM notifikasi.notifikasi WHERE jenis = 'RINGKASAN_SYARIKAT' AND syarikat_id = @s", new { s });
        Assert.Contains("Amaran: 1 (1 kritikal)", isi);
        Assert.Contains("tanpa isyarat GPS lebih 24 jam: 1 daripada 1", isi);
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM notifikasi.notifikasi WHERE jenis = 'RINGKASAN_MINGGUAN' AND syarikat_id IS NULL)"));

        var res = await Admin().PostAsync("/api/pentadbiran/ringkasan/hantar", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Kualiti_data_mengikut_peranan()
    {
        var (a, noA) = await SyarikatSenyapAsync();
        var (b, noB) = await SyarikatSenyapAsync();

        var semua = await Admin().GetFromJsonAsync<LaporanKualiti>("/api/kualiti-data");
        var senyap = semua!.Senarai.Single(x => x.Kod == "KENDERAAN_SENYAP");
        Assert.True(senyap.Jumlah >= 2);
        Assert.Contains(semua.Senarai, x => x.Kod == "PUSPAKOM" && x.Baris.Any(r => r.Rujukan == noA));

        var op = factory.ClientAs("op-a", [Peranan.PengendaliSyarikat], a);
        var milikA = await op.GetFromJsonAsync<LaporanKualiti>($"/api/kualiti-data?syarikat={b}");
        Assert.Equal(a, milikA!.SyarikatId); // the query cannot widen an operator's scope
        var baris = milikA.Senarai.SelectMany(x => x.Baris).ToList();
        Assert.Contains(baris, r => r.Rujukan == noA);
        Assert.DoesNotContain(baris, r => r.Rujukan == noB || r.SyarikatId == b);
        Assert.Equal(0, milikA.Senarai.Single(x => x.Kod == "PEMANDU_TANPA_SYARIKAT").Jumlah);

        var awam = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await awam.GetAsync("/api/kualiti-data")).StatusCode);
    }
}
