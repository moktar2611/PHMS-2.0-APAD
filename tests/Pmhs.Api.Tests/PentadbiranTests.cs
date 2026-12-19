using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

public sealed class PentadbiranTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin(string nama = "pentadbir") => factory.ClientAs(nama, [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<string> SyarikatBaruAsync(bool aktif = true)
    {
        var id = Unik("T-");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Ujian", null, aktif));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return id;
    }

    [Theory]
    [InlineData("/api/pentadbiran/syarikat")]
    [InlineData("/api/pentadbiran/kenderaan")]
    [InlineData("/api/pentadbiran/parameter")]
    [InlineData("/api/pentadbiran/audit")]
    [InlineData("/api/pentadbiran/pengguna")]
    [InlineData("/api/pentadbiran/status")]
    public async Task Modul_pentadbiran_hanya_untuk_pentadbir(string url)
    {
        Assert.Equal(HttpStatusCode.OK, (await Admin().GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("bppp", [Peranan.PegawaiBppp]).GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("op", [Peranan.PengendaliSyarikat], "SYK001").GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Syarikat_dinormalkan_dan_pendua_ditolak()
    {
        var id = Unik("t-");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "  Nama  ", " ", true));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var s = await res.Content.ReadFromJsonAsync<SyarikatMasuk>();
        Assert.Equal(id.ToUpperInvariant(), s!.Id);
        Assert.Equal("Nama", s.Nama);
        Assert.Null(s.NoLesen);

        var pendua = await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id.ToUpperInvariant(), "Lain", null, true));
        Assert.Equal(HttpStatusCode.BadRequest, pendua.StatusCode);
    }

    [Fact]
    public async Task Kenderaan_perlu_syarikat_wujud_dan_no_pendaftaran_dinormalkan()
    {
        var syarikat = await SyarikatBaruAsync();
        var tiada = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk("ABC1", "TIADA-SYK", "TEKSI", null));
        Assert.Equal(HttpStatusCode.BadRequest, tiada.StatusCode);

        var no = Unik("WA");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk($"{no[..2]} {no[2..]}-", syarikat, "TEKSI", null));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var senarai = await Admin().GetFromJsonAsync<List<Kenderaan>>($"/api/pentadbiran/kenderaan?syarikat={syarikat}");
        var k = Assert.Single(senarai!);
        Assert.Equal(no, k.NoPendaftaran);
        Assert.Null(k.HadLajuKmj);
        Assert.Equal(110, k.HadLajuBerkesanKmj); // TEKSI default
    }

    [Fact]
    public async Task Parameter_di_luar_julat_ditolak_dan_perubahan_diaudit()
    {
        var luar = await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/papan_pemuka.laju_bergerak_kmj", new ParameterMasuk(500));
        Assert.Equal(HttpStatusCode.BadRequest, luar.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/tiada", new ParameterMasuk(1))).StatusCode);

        var ok = await Admin("pentadbir-param").PutAsJsonAsync("/api/pentadbiran/parameter/papan_pemuka.laju_bergerak_kmj", new ParameterMasuk(5));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var audit = await Admin().GetFromJsonAsync<JsonElement>("/api/pentadbiran/audit?pelaku=pentadbir-param&tindakan=PARAMETER_DIKEMAS_KINI");
        var rekod = audit.GetProperty("rekod").EnumerateArray().ToList();
        Assert.NotEmpty(rekod);
        Assert.Equal("papan_pemuka.laju_bergerak_kmj", rekod[0].GetProperty("sasaran").GetString());
    }

    [Fact]
    public async Task Log_audit_tidak_boleh_diubah_atau_dipadam()
    {
        await SyarikatBaruAsync();
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await Assert.ThrowsAsync<PostgresException>(async () =>
            await ds.CreateCommand("UPDATE tadbir.log_audit SET pelaku = 'x'").ExecuteNonQueryAsync());
        await Assert.ThrowsAsync<PostgresException>(async () =>
            await ds.CreateCommand("DELETE FROM tadbir.log_audit").ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Cipta_pengguna_pulangkan_kata_laluan_sementara_dan_diaudit()
    {
        var syarikat = await SyarikatBaruAsync();
        var nama = Unik("op.").ToLowerInvariant();
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk(nama.ToUpperInvariant(), "Op", "Satu", $"{nama}@pmhs.invalid", syarikat.ToLowerInvariant(), [Peranan.PengendaliSyarikat]));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetString()!;
        Assert.Equal(factory.Pengguna.KataLaluan[id], body.GetProperty("kataLaluanSementara").GetString());

        var p = factory.Pengguna.Pengguna[id];
        Assert.Equal(nama, p.NamaPengguna);
        Assert.Equal(syarikat, p.SyarikatId);

        var audit = await Admin().GetFromJsonAsync<JsonElement>($"/api/pentadbiran/audit?sasaran={nama}");
        var rekod = Assert.Single(audit.GetProperty("rekod").EnumerateArray());
        Assert.Equal(TindakanAudit.PenggunaDicipta, rekod.GetProperty("tindakan").GetString());
        Assert.DoesNotContain(body.GetProperty("kataLaluanSementara").GetString()!, rekod.GetProperty("butiran").GetString());
    }

    [Fact]
    public async Task Peraturan_peranan_dan_syarikat_dikuatkuasakan()
    {
        var aktif = await SyarikatBaruAsync();
        var tidakAktif = await SyarikatBaruAsync(aktif: false);

        async Task<HttpStatusCode> Cipta(string[] peranan, string? syarikat) =>
            (await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
                new PenggunaMasuk(Unik("u").ToLowerInvariant(), "A", "B", $"{Guid.NewGuid():N}@pmhs.invalid", syarikat, peranan))).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([], null));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.SistemTelematik], null));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.PengendaliSyarikat], null));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.PengendaliSyarikat, Peranan.PegawaiBppp], aktif));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.PegawaiBppp], aktif));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.PengendaliSyarikat], "TIADA-SYK"));
        Assert.Equal(HttpStatusCode.BadRequest, await Cipta([Peranan.PengendaliSyarikat], tidakAktif));
        Assert.Equal(HttpStatusCode.Created, await Cipta([Peranan.PegawaiBppp, Peranan.PegawaiUppl], null));
    }

    [Fact]
    public async Task Pentadbir_tidak_boleh_menyahaktif_atau_membuang_peranan_sendiri()
    {
        const string id = "pentadbir-diri";
        factory.Pengguna.Pengguna[id] = new Pengguna(id, id, "P", "D", "diri@pmhs.invalid", true, null,
            [Peranan.PentadbirSistem], true, [], DateTimeOffset.UtcNow);
        var admin = Admin(id); // token sub == id

        var nyahaktif = await admin.PutAsJsonAsync($"/api/pentadbiran/pengguna/{id}",
            new PenggunaMasuk(id, "P", "D", "diri@pmhs.invalid", null, [Peranan.PentadbirSistem], Aktif: false));
        Assert.Equal(HttpStatusCode.BadRequest, nyahaktif.StatusCode);

        var buangPeranan = await admin.PutAsJsonAsync($"/api/pentadbiran/pengguna/{id}",
            new PenggunaMasuk(id, "P", "D", "diri@pmhs.invalid", null, [Peranan.PegawaiBppp]));
        Assert.Equal(HttpStatusCode.BadRequest, buangPeranan.StatusCode);

        var lain = await Admin("pentadbir-lain").PutAsJsonAsync($"/api/pentadbiran/pengguna/{id}",
            new PenggunaMasuk(id, "P", "D", "diri@pmhs.invalid", null, [Peranan.PegawaiBppp]));
        Assert.Equal(HttpStatusCode.NoContent, lain.StatusCode);
        Assert.Equal([Peranan.PegawaiBppp], factory.Pengguna.Pengguna[id].Peranan);
    }

    [Fact]
    public async Task Set_semula_2fa_dan_kata_laluan()
    {
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk(Unik("r").ToLowerInvariant(), "R", "S", $"{Guid.NewGuid():N}@pmhs.invalid", null, [Peranan.PegawaiBat]));
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var lama = factory.Pengguna.KataLaluan[id];

        Assert.Equal(HttpStatusCode.NoContent, (await Admin().PostAsync($"/api/pentadbiran/pengguna/{id}/set-semula-2fa", null)).StatusCode);
        var kl = await Admin().PostAsync($"/api/pentadbiran/pengguna/{id}/set-semula-kata-laluan", null);
        Assert.Equal(HttpStatusCode.OK, kl.StatusCode);
        Assert.NotEqual(lama, factory.Pengguna.KataLaluan[id]);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PostAsync("/api/pentadbiran/pengguna/tiada/set-semula-2fa", null)).StatusCode);
    }

    [Fact]
    public void Kata_laluan_sementara_memenuhi_polisi_realm()
    {
        for (var i = 0; i < 200; i++)
        {
            var k = PenggunaEndpoints.JanaKataLaluanSementara();
            Assert.Equal(16, k.Length);
            Assert.Contains(k, char.IsUpper);
            Assert.Contains(k, char.IsLower);
            Assert.Contains(k, char.IsDigit);
            Assert.Contains(k, c => !char.IsLetterOrDigit(c));
        }
    }

    [Theory]
    [InlineData("wxy 1234", "WXY1234")]
    [InlineData("WXY-1234", "WXY1234")]
    [InlineData(" pka2211 ", "PKA2211")]
    public void No_pendaftaran_dinormalkan(string masuk, string jangka) =>
        Assert.Equal(jangka, RujukanEndpoints.NormalkanNoPendaftaran(masuk));
}
