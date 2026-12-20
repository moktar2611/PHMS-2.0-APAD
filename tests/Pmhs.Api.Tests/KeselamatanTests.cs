using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;

namespace Pmhs.Api.Tests;

/// <summary>Hardening checks from the post-merge security review.</summary>
public sealed class KeselamatanTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private sealed record Saya(string? Nama, string[] Peranan, string? SyarikatId);

    [Fact]
    public async Task Token_klien_aplikasi_pemandu_hanya_peranan_pemandu()
    {
        var c = factory.ClientAs("pentadbir", [Peranan.PentadbirSistem, Peranan.Pemandu], "SYK001", azp: "pmhs-aplikasi-pemandu");
        var saya = await c.GetFromJsonAsync<Saya>("/api/saya");
        Assert.Equal([Peranan.Pemandu], saya!.Peranan);
        Assert.Null(saya.SyarikatId);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/pentadbiran/ping")).StatusCode);
    }

    [Fact]
    public async Task Token_klien_portal_kekal_peranan_penuh()
    {
        var c = factory.ClientAs("pentadbir", [Peranan.PentadbirSistem], azp: "pmhs-web");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/pentadbiran/ping")).StatusCode);
    }

    [Fact]
    public async Task Kategori_permit_boleh_dibaca_pegawai_dan_pengendali_tetapi_tidak_diubah()
    {
        var op = factory.ClientAs("operator1", [Peranan.PengendaliSyarikat], "SYK001");
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/rujukan/kategori-permit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/pentadbiran/kategori-permit")).StatusCode);
        var bppp = factory.ClientAs("bppp1", [Peranan.PegawaiBppp]);
        Assert.Equal(HttpStatusCode.OK, (await bppp.GetAsync("/api/rujukan/kategori-permit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("x", [Peranan.Pemandu]).GetAsync("/api/rujukan/kategori-permit")).StatusCode);
    }

    [Fact]
    public async Task Respons_ada_pengepala_nosniff()
    {
        var res = await factory.CreateClient().GetAsync("/health/live");
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Import_gtfs_menolak_bom_zip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var s = zip.CreateEntry("stops.txt", CompressionLevel.SmallestSize).Open();
            var baris = new byte[1024 * 1024];
            Array.Fill(baris, (byte)'a');
            for (var i = 0; i < GtfsEndpoints.MaksNyahmampatMb + 1; i++) await s.WriteAsync(baris);
        }
        Assert.True(ms.Length < 5 * 1024 * 1024);
        using var borang = new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "fail", "gtfs.zip" } };
        var res = await factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]).PostAsync("/api/bas/gtfs/import?syarikat=SYK001", borang);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("dinyahmampat", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BacaTerhad_berhenti_selepas_had()
    {
        Assert.Equal("abc", await GtfsEndpoints.BacaTerhadAsync(new MemoryStream(Encoding.UTF8.GetBytes("abc")), 3, default));
        Assert.Null(await GtfsEndpoints.BacaTerhadAsync(new MemoryStream(Encoding.UTF8.GetBytes("abcd")), 3, default));
    }

    [Fact]
    public void Konfigurasi_dev_ditolak_di_luar_pembangunan()
    {
        var dev = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Keycloak:Authority"] = "http://localhost:8080/realms/pmhs",
            ["Keycloak:RequireHttpsMetadata"] = "false",
            ["Keycloak:AdminClientSecret"] = "pmhs-api-pentadbiran-dev-secret",
            ["Mqtt:Hos"] = "broker",
        }).Build();
        var masalah = KonfigurasiSelamat.Masalah(dev).ToList();
        Assert.Contains(masalah, m => m.Contains("AdminClientSecret"));
        Assert.Contains(masalah, m => m.Contains("RequireHttpsMetadata"));
        Assert.Contains(masalah, m => m.Contains("https"));
        Assert.Contains(masalah, m => m.Contains("Mqtt:Tls"));
        Assert.Contains(masalah, m => m.Contains("NamaPengguna"));
        Assert.Contains(masalah, m => m.Contains("Captcha:Kunci"));
        Assert.Contains(masalah, m => m.Contains("Kripto:KunciKp"));

        var prod = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Keycloak:Authority"] = "https://sso.apad.gov.my/realms/pmhs",
            ["Keycloak:AdminClientSecret"] = "dari-openbao",
            ["Mqtt:Hos"] = "mqtt.apad.gov.my",
            ["Mqtt:Tls"] = "true",
            ["Mqtt:NamaPengguna"] = "pmhs-api",
            ["Captcha:Kunci"] = "dari-openbao-juga",
            ["Kripto:KunciKp"] = "kunci-rawak-panjang-daripada-openbao-1234567890",
        }).Build();
        Assert.Empty(KonfigurasiSelamat.Masalah(prod));
    }
}
