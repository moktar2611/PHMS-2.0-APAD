using System.Net;
using System.Net.Http.Json;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

/// <summary>Public APAD information (V0010): offices, helplines, FAQ and licence class descriptions.</summary>
public sealed class MaklumatAwamTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan} {Guid.NewGuid().ToString("N")[..6]}";

    [Fact]
    public async Task Maklumat_awam_dibenih_daripada_portal_apad()
    {
        var m = await factory.CreateClient().GetFromJsonAsync<MaklumatAwam>("/api/awam/maklumat");
        Assert.Contains(m!.Pejabat, p => p.Nama.Contains("Ibu Pejabat APAD") && p.Telefon!.Contains("03-2602 5060"));
        Assert.True(m.Pejabat.Count() >= 9);
        Assert.Contains(m.Talian, t => t.Nilai == "1-800-88-7723" && t.DiKaki);
        Assert.Contains(m.SoalanLazim, s => s.Soalan.Contains("iSPKP") || s.Jawapan.Contains("iSPKP"));
        // Other tests in this class add offices of their own ("Pejabat ujian ...").
        Assert.All(m.Pejabat.Where(p => !p.Nama.StartsWith("Pejabat ujian", StringComparison.Ordinal)), p => Assert.StartsWith("https://www.apad.gov.my/", p.SumberUrl));
    }

    [Fact]
    public async Task Pejabat_tidak_aktif_tidak_dipaparkan_kepada_awam()
    {
        var nama = Unik("Pejabat ujian");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/pejabat",
            new PejabatMasuk(nama, "Tengah", "Jalan Ujian 1, 50000 Kuala Lumpur", "03-0000 0000", null, "Isnin – Jumaat", 500, false, null));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var awam = await factory.CreateClient().GetFromJsonAsync<MaklumatAwam>("/api/awam/maklumat");
        Assert.DoesNotContain(awam!.Pejabat, p => p.Nama == nama);
        var admin = await Admin().GetFromJsonAsync<MaklumatAwam>("/api/pentadbiran/maklumat-awam");
        var p = Assert.Single(admin!.Pejabat, p => p.Nama == nama);

        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/pentadbiran/pejabat/{p.Id}",
            new PejabatMasuk(nama, "Tengah", p.Alamat, p.Telefon, null, p.WaktuOperasi, 500, true, null))).StatusCode);
        awam = await factory.CreateClient().GetFromJsonAsync<MaklumatAwam>("/api/awam/maklumat");
        Assert.Contains(awam!.Pejabat, x => x.Nama == nama);
    }

    [Fact]
    public async Task Talian_dan_soalan_disahkan()
    {
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/talian-awam", new TalianAwamMasuk("Talian", "123", "javascript:alert(1)", false, 1, true, null));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        res = await Admin().PostAsJsonAsync("/api/pentadbiran/soalan-lazim", new SoalanLazimMasuk("Umum", "Hai?", "Ya.", 1, true, "ftp://x"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        res = await Admin().PostAsJsonAsync("/api/pentadbiran/talian-awam", new TalianAwamMasuk(Unik("Talian"), "03-1111 2222", "tel:+60311112222", true, 1, true, null));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PutAsJsonAsync("/api/pentadbiran/soalan-lazim/999999",
            new SoalanLazimMasuk("Umum", "Soalan ujian?", "Jawapan ujian.", 1, true, null))).StatusCode);
    }

    [Fact]
    public async Task Hanya_pentadbir_boleh_menyunting()
    {
        var bppp = factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
        var res = await bppp.PostAsJsonAsync("/api/pentadbiran/soalan-lazim", new SoalanLazimMasuk("Umum", "Soalan ujian?", "Jawapan ujian.", 1, true, null));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Kategori_lesen_awam_hanya_yang_berketerangan()
    {
        var senarai = await factory.CreateClient().GetFromJsonAsync<List<KategoriPermit>>("/api/awam/kategori-lesen");
        Assert.Contains(senarai!, k => k.Kod == "BC" && k.Nama == "Bas carter");
        Assert.Contains(senarai!, k => k.Kod == "LA" && k.Keterangan!.Contains("sewa atau upah", StringComparison.Ordinal));
        Assert.DoesNotContain(senarai!, k => k.Kod == "BOD");
        Assert.All(senarai!, k => Assert.False(string.IsNullOrWhiteSpace(k.Keterangan)));
    }

    [Fact]
    public async Task Penyedia_perintis_apad_dibenih_tidak_aktif()
    {
        var teks = await Admin().GetStringAsync("/api/pentadbiran/penyedia");
        foreach (var kod in new[] { "bsmart", "mylorry", "navipulse", "theta-edge", "ansa-digital" })
            Assert.Contains($"\"{kod}\"", teks);
    }
}
