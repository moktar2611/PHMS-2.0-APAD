using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Tests;

/// <summary>V0023: PostgreSQL row-level security on company tables for operator connections.</summary>
public sealed class KeselamatanBarisTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<(string Syarikat, string No)> SyarikatDanKenderaanAsync()
    {
        var s = Unik("R-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(s, "Syarikat RLS", null))).StatusCode);
        var no = Unik("RL");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, s, "BAS_HENTI", null, KategoriPermit: "BB", KapasitiPenumpang: 40));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (s, RujukanEndpoints.NormalkanNoPendaftaran(no));
    }

    [Fact]
    public async Task Sambungan_pengendali_hanya_melihat_dan_menulis_baris_syarikat_sendiri()
    {
        var (a, noA) = await SyarikatDanKenderaanAsync();
        var (b, noB) = await SyarikatDanKenderaanAsync();
        var sumber = factory.Services.GetRequiredService<SumberDataSyarikat>();

        await using (var conn = await sumber.Untuk(a).OpenConnectionAsync())
        {
            // Even a query with no company filter returns only company A's rows.
            var nampak = (await conn.QueryAsync<string>("SELECT no_pendaftaran FROM teras.kenderaan")).ToList();
            Assert.Contains(noA, nampak);
            Assert.DoesNotContain(noB, nampak);
            Assert.Equal(0, await conn.ExecuteAsync("UPDATE teras.kenderaan SET aktif = aktif WHERE no_pendaftaran = @noB", new { noB }));
            Assert.Equal(0, await conn.ExecuteAsync("DELETE FROM telematik.amaran WHERE syarikat_id = @b", new { b }));

            // Writing a row for another company is refused by the policy.
            var e = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync("""
                INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej)
                VALUES (now(), @noB, @b, 'SOS', 'TINGGI', 'cubaan')
                """, new { noB, b }));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState);
        }

        // Officers, jobs and the public use the normal connection: everything is visible.
        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            var semua = (await conn.QueryAsync<string>("SELECT no_pendaftaran FROM teras.kenderaan WHERE no_pendaftaran = ANY (@n)", new { n = new[] { noA, noB } })).ToList();
            Assert.Equal(2, semua.Count);
        }

        // An id that does not fit the options string gets a pool that sees nothing.
        await using (var conn = await sumber.Untuk("A B'; DROP").OpenConnectionAsync())
        {
            Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM teras.kenderaan"));
        }
    }

    [Fact]
    public void Hanya_pengendali_dihadkan_dan_permintaannya_mendapat_sumber_syarikat()
    {
        static ClaimsPrincipal Pengguna(string peranan, string? syarikat)
        {
            var c = new List<Claim> { new(ClaimTypes.Role, peranan) };
            if (syarikat is not null) c.Add(new Claim(PenggunaSemasa.SyarikatIdClaim, syarikat));
            return new ClaimsPrincipal(new ClaimsIdentity(c, "ujian"));
        }
        Assert.Equal("SYK9", SumberDataSyarikat.SyarikatTerhad(Pengguna(Peranan.PengendaliSyarikat, "SYK9")));
        Assert.Null(SumberDataSyarikat.SyarikatTerhad(Pengguna(Peranan.PegawaiBppp, "SYK9")));
        Assert.Null(SumberDataSyarikat.SyarikatTerhad(Pengguna(Peranan.Pemandu, "SYK9")));
        Assert.Null(SumberDataSyarikat.SyarikatTerhad(new ClaimsPrincipal(new ClaimsIdentity())));

        var sumber = factory.Services.GetRequiredService<SumberDataSyarikat>();
        using var skop = factory.Services.CreateScope();
        var p = new PenyediaPerkhidmatanSyarikat(skop.ServiceProvider, sumber.Untuk("SYK9"));
        Assert.Same(sumber.Untuk("SYK9"), p.GetRequiredService<NpgsqlDataSource>());
        Assert.NotSame(factory.Services.GetRequiredService<NpgsqlDataSource>(), p.GetRequiredService<NpgsqlDataSource>());
        Assert.NotNull(p.GetService<IHttpContextAccessor>() ?? (object)p.GetRequiredService<SumberDataSyarikat>());
    }
}
