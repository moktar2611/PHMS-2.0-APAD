using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

public sealed class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    [Fact]
    public async Task Tanpa_token_ditolak_401()
    {
        var res = await factory.CreateClient().GetAsync("/api/saya");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Token_audiens_salah_ditolak_401()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", ApiFactory.Token("x", [Peranan.PentadbirSistem], audience: "lain"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/saya")).StatusCode);
    }

    [Fact]
    public async Task Health_ready_tanpa_log_masuk()
    {
        var res = await factory.CreateClient().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Pangkalan_data_ada_postgis_timescaledb_dan_hypertable()
    {
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var cmd = ds.CreateCommand("""
            SELECT (SELECT count(*) FROM pg_extension WHERE extname IN ('postgis', 'timescaledb')),
                   (SELECT count(*) FROM timescaledb_information.hypertables
                     WHERE hypertable_schema = 'telematik' AND hypertable_name = 'kedudukan')
            """);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        Assert.Equal(2L, r.GetInt64(0));
        Assert.Equal(1L, r.GetInt64(1));
    }

    [Fact]
    public async Task Pentadbiran_hanya_untuk_pentadbir()
    {
        Assert.Equal(HttpStatusCode.OK,
            (await factory.ClientAs("admin", [Peranan.PentadbirSistem]).GetAsync("/api/pentadbiran/ping")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.ClientAs("bppp", [Peranan.PegawaiBppp]).GetAsync("/api/pentadbiran/ping")).StatusCode);
    }

    [Fact]
    public async Task Pegawai_tidak_boleh_hantar_data_telematik()
    {
        var res = await factory.ClientAs("bppp", [Peranan.PegawaiBppp])
            .PostAsJsonAsync("/api/telematik/kedudukan", new[] { Rekod("AAA1", "SYK001") });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Data_tidak_sah_ditolak_400()
    {
        var res = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", new[] { Rekod("AAA1", "SYK001") with { Latitud = 100 } });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Pengendali_hanya_nampak_kenderaan_syarikat_sendiri()
    {
        var hantar = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", new[]
        {
            Rekod("RLS111", "SYK-A"),
            Rekod("RLS222", "SYK-B"),
        });
        Assert.Equal(HttpStatusCode.Accepted, hantar.StatusCode);

        var operatorA = await factory.ClientAs("opA", [Peranan.PengendaliSyarikat], "SYK-A")
            .GetFromJsonAsync<List<KedudukanTerkini>>("/api/telematik/kedudukan-terkini");
        Assert.Contains(operatorA!, k => k.NoPendaftaran == "RLS111");
        Assert.DoesNotContain(operatorA!, k => k.SyarikatId != "SYK-A");

        var pegawai = await factory.ClientAs("uppl", [Peranan.PegawaiUppl])
            .GetFromJsonAsync<List<KedudukanTerkini>>("/api/telematik/kedudukan-terkini");
        Assert.Contains(pegawai!, k => k.NoPendaftaran == "RLS111");
        Assert.Contains(pegawai!, k => k.NoPendaftaran == "RLS222");
    }

    [Fact]
    public async Task Pengendali_tanpa_syarikat_ditolak_403()
    {
        var res = await factory.ClientAs("opX", [Peranan.PengendaliSyarikat]).GetAsync("/api/telematik/kedudukan-terkini");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Kedudukan_terkini_pulangkan_rekod_paling_baru_dan_koordinat_betul()
    {
        var lama = Rekod("TERKINI1", "SYK-C") with { Masa = DateTimeOffset.UtcNow.AddMinutes(-10), Latitud = 1, Longitud = 103 };
        var baru = Rekod("TERKINI1", "SYK-C") with { Latitud = 2.5, Longitud = 102.25 };
        await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", new[] { lama, baru });

        var rows = await factory.ClientAs("bppp", [Peranan.PegawaiBppp])
            .GetFromJsonAsync<List<KedudukanTerkini>>("/api/telematik/kedudukan-terkini");
        var k = Assert.Single(rows!, r => r.NoPendaftaran == "TERKINI1");
        Assert.Equal(2.5, k.Latitud, 6);
        Assert.Equal(102.25, k.Longitud, 6);
    }

    private static KedudukanMasuk Rekod(string noPendaftaran, string syarikat) =>
        new(DateTimeOffset.UtcNow, noPendaftaran, syarikat, 3.139, 101.6869, 50f, 180f);
}
