using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Integrasi;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

public sealed class PangkalanDataPemanduTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private HttpClient Operator(string syarikat, string nama = "op") => factory.ClientAs(nama, [Peranan.PengendaliSyarikat], syarikat);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    /// <summary>Random 12-digit IC ending in the given digit (the stubs key off the last digit).</summary>
    private static string Kp(int digitAkhir) => $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}{digitAkhir}";

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("P-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat PDP", null))).StatusCode);
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat)
    {
        var no = Unik("PDP");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_EKSPRES", null))).StatusCode);
        return no;
    }

    private async Task<Guid> DaftarOlehPengendaliAsync(string syarikat, string kp, string nama = "Ahmad bin Ali")
    {
        var res = await Operator(syarikat).PostAsJsonAsync("/api/pengendali/pemandu", new PemanduPengendaliMasuk(kp, nama, "012-3456789"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<T> SqlAsync<T>(string sql, object? param = null)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        return await conn.ExecuteScalarAsync<T>(sql, param) ?? default!;
    }

    // ---------- Pure rules ----------

    [Fact]
    public void Skor_ditolak_mengikut_pemberat_dan_kategori_risiko()
    {
        var p = new Dictionary<string, int>();
        Assert.Equal((100, "RENDAH"), SkorPrestasi.Kira(new Dictionary<string, int>(), 0, 0, p));
        var amaran = new Dictionary<string, int> { ["LAJU_BERLEBIHAN"] = 3, ["BREK_KASAR"] = 2, ["HENTAMAN"] = 1, ["SOS"] = 5 };
        // 3*2 + 2*1 + 1*10 + 1 aduan*5 + 1 saman*3 = 26 ; SOS does not count
        Assert.Equal((74, "SEDERHANA"), SkorPrestasi.Kira(amaran, 1, 1, p));
        Assert.Equal((0, "TINGGI"), SkorPrestasi.Kira(new Dictionary<string, int> { ["HENTAMAN_DISYAKI"] = 20 }, 0, 0, p));
    }

    [Theory]
    [InlineData("BARU", "DALAM_SIASATAN", true)]
    [InlineData("BARU", "SELESAI", true)]
    [InlineData("SELESAI", "DALAM_SIASATAN", true)]
    [InlineData("SELESAI", "BARU", false)]
    [InlineData("DALAM_SIASATAN", "BARU", false)]
    public void Peralihan_status_aduan(string dari, string ke, bool sah) => Assert.Equal(sah, AduanEndpoints.PeralihanSah(dari, ke));

    [Fact]
    public void No_kp_dinormalkan_dan_ditopeng()
    {
        Assert.Equal("900101145678", RepositoriPemandu.NormalkanKp("900101-14-5678"));
        Assert.Null(RepositoriPemandu.NormalkanKp("90010114567"));
        Assert.Equal("******-**-5678", RepositoriPemandu.TopengKp("900101145678"));
        Assert.Matches("^[A-Za-z0-9_-]{22}$", RepositoriPemandu.KodQrBaharu());
        Assert.Matches("^ADU-[0-9]{6}-[2-9A-Z]{6}$", AwamEndpoints.NoRujukanBaharu());
    }

    // ---------- Access ----------

    [Theory]
    [InlineData("/api/pemandu")]
    [InlineData("/api/aduan")]
    public async Task Pangkalan_data_penuh_untuk_pegawai_apad_sahaja(string url)
    {
        Assert.Equal(HttpStatusCode.OK, (await Admin().GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.ClientAs("bppp", [Peranan.PegawaiBppp]).GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator("SYK001").GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Modul_pengendali_perlu_syarikat_id()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("op-tanpa", [Peranan.PengendaliSyarikat]).GetAsync("/api/pengendali/pemandu")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Admin().GetAsync("/api/pengendali/pemandu")).StatusCode);
    }

    // ---------- Repository and agencies ----------

    [Fact]
    public async Task Pentadbir_daftar_pemandu_dan_data_agensi_diisi_daripada_stub()
    {
        var syarikat = await SyarikatAsync();
        var kp = Kp(3); // stub: PSV valid, one unpaid PDRM summons, AADK LULUS
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Siti binti Abu", null, syarikat));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var profil = await Admin().GetFromJsonAsync<ProfilPemandu>($"/api/pemandu/{id}", Json);
        Assert.Equal(kp, profil!.NoKp);
        Assert.Contains(profil.Lesen, l => l.Jenis == "PSV" && l.Status == "SAH");
        Assert.Equal("LULUS", profil.Ringkasan.StatusSaringan);
        Assert.Equal(1, profil.Ringkasan.Prestasi.SamanBelumSelesai);
        Assert.Equal(97, profil.Ringkasan.Prestasi.Skor);
        Assert.NotNull(profil.AgensiDisemakPada);

        var pendua = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp[..6] + "-" + kp[6..8] + "-" + kp[8..], "Lain", null, null));
        Assert.Equal(HttpStatusCode.BadRequest, pendua.StatusCode);
    }

    [Fact]
    public async Task Agensi_gagal_simpan_data_lama_dan_dilaporkan()
    {
        var tetapan = factory.Services.GetRequiredService<TetapanIntegrasi>();
        var syarikat = await SyarikatAsync();
        var id = await DaftarOlehPengendaliAsync(syarikat, Kp(7));
        tetapan.StubGagal = ["PDRM"];
        try
        {
            var res = await Admin().PostAsync($"/api/pemandu/{id}/segerak", null);
            var hasil = await res.Content.ReadFromJsonAsync<HasilSegerak>(Json);
            Assert.Equal(["PDRM"], hasil!.AgensiGagal);
            var profil = await Admin().GetFromJsonAsync<ProfilPemandu>($"/api/pemandu/{id}", Json);
            Assert.Contains(profil!.Rekod, r => r.Sumber == "PDRM"); // old summons kept

            var status = await Admin().GetFromJsonAsync<List<StatusIntegrasi>>("/api/pentadbiran/integrasi", Json);
            var pdrm = Assert.Single(status!, s => s.Sistem == "PDRM");
            Assert.True(pdrm.Stub);
            Assert.True(pdrm.Gagal24j >= 1);
            var uji = await (await Admin().PostAsync("/api/pentadbiran/integrasi/pdrm/uji", null)).Content.ReadFromJsonAsync<HasilUjiCapaian>(Json);
            Assert.False(uji!.Berjaya);
        }
        finally
        {
            tetapan.StubGagal = [];
        }
    }

    // ---------- Modul Pengendali ----------

    [Fact]
    public async Task Pengendali_tidak_boleh_mengambil_pemandu_syarikat_lain()
    {
        var a = await SyarikatAsync();
        var b = await SyarikatAsync();
        var kp = Kp(4);
        var id = await DaftarOlehPengendaliAsync(a, kp);

        var res = await Operator(b).PostAsJsonAsync("/api/pengendali/pemandu", new PemanduPengendaliMasuk(kp, "Orang Lain", null));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(b).GetAsync($"/api/pengendali/pemandu/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(b).GetAsync($"/api/pemandu/{id}/kad-qr.svg")).StatusCode);
        var svg = await Operator(a).GetAsync($"/api/pemandu/{id}/kad-qr.svg");
        Assert.True(svg.IsSuccessStatusCode, $"{svg.StatusCode} {await svg.Content.ReadAsStringAsync()}");
        Assert.Equal("image/svg+xml", svg.Content.Headers.ContentType?.MediaType);

        // Released by A, then B can register them.
        Assert.Equal(HttpStatusCode.OK, (await Operator(a).PostAsync($"/api/pengendali/pemandu/{id}/lepas", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Operator(b).PostAsJsonAsync("/api/pengendali/pemandu", new PemanduPengendaliMasuk(kp, "Nama Baharu", null))).StatusCode);
    }

    [Fact]
    public async Task Amaran_semasa_penugasan_menjejaskan_skor_pemandu()
    {
        var syarikat = await SyarikatAsync();
        var no = await KenderaanAsync(syarikat);
        var lain = await KenderaanAsync(await SyarikatAsync());
        var id = await DaftarOlehPengendaliAsync(syarikat, Kp(6));

        var salah = await Operator(syarikat).PostAsJsonAsync("/api/penugasan", new PenugasanMasuk(id, lain));
        Assert.Equal(HttpStatusCode.BadRequest, salah.StatusCode);
        var tugas = await Operator(syarikat).PostAsJsonAsync("/api/penugasan", new PenugasanMasuk(id, no));
        Assert.Equal(HttpStatusCode.Created, tugas.StatusCode);

        // Alerts before the assignment do not count; during it they do.
        await SqlAsync<int>("""
            INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej) VALUES
              (now() - interval '2 days', @no, @syarikat, 'LAJU_BERLEBIHAN', 'TINGGI', 'sebelum'),
              (now(), @no, @syarikat, 'LAJU_BERLEBIHAN', 'TINGGI', 'semasa'),
              (now(), @no, @syarikat, 'HENTAMAN', 'KRITIKAL', 'semasa')
            """, new { no, syarikat });

        var r = await Operator(syarikat).GetFromJsonAsync<JsonElement>($"/api/pengendali/pemandu/{id}");
        var prestasi = r.GetProperty("ringkasan").GetProperty("prestasi");
        Assert.Equal(88, prestasi.GetProperty("skor").GetInt32()); // 100 - 2 - 10
        Assert.Equal(1, prestasi.GetProperty("hentaman").GetInt32());

        var senarai = await Operator(syarikat).GetFromJsonAsync<List<PemanduSenarai>>("/api/pengendali/pemandu", Json);
        Assert.Equal(no, Assert.Single(senarai!).KenderaanSemasa);
    }

    [Fact]
    public async Task Carian_dicaj_sekali_lihat_semula_percuma_dan_tiada_padanan_percuma()
    {
        var pemilik = await SyarikatAsync();
        var pencari = await SyarikatAsync();
        var kp = Kp(9); // AADK GAGAL
        await DaftarOlehPengendaliAsync(pemilik, kp, "Rahim bin Osman");

        var tanpaAkuan = await Operator(pencari).PostAsJsonAsync("/api/pengendali/carian", new CarianMasuk(kp, "PENGAMBILAN", false));
        Assert.Equal(HttpStatusCode.BadRequest, tanpaAkuan.StatusCode);

        var h1 = await (await Operator(pencari).PostAsJsonAsync("/api/pengendali/carian", new CarianMasuk(kp, "PENGAMBILAN", true))).Content.ReadFromJsonAsync<HasilCarian>(Json);
        Assert.True(h1!.Dijumpai);
        Assert.Equal(500, h1.CajSen);
        Assert.Equal("GAGAL", h1.Ringkasan!.StatusSaringan);
        Assert.Equal("Rahim bin Osman", h1.Ringkasan.Nama);
        Assert.StartsWith("******-**-", h1.Ringkasan.NoKpBertopeng);

        var h2 = await (await Operator(pencari).PostAsJsonAsync("/api/pengendali/carian", new CarianMasuk(kp, "PENGAMBILAN", true))).Content.ReadFromJsonAsync<HasilCarian>(Json);
        Assert.Equal(0, h2!.CajSen);
        Assert.False(h2.CajBaharu);

        var tiada = await (await Operator(pencari).PostAsJsonAsync("/api/pengendali/carian", new CarianMasuk(Kp(1), "PENGAMBILAN", true))).Content.ReadFromJsonAsync<HasilCarian>(Json);
        Assert.False(tiada!.Dijumpai);
        Assert.Equal(0, tiada.CajSen);

        Assert.Equal(HttpStatusCode.OK, (await Operator(pencari).GetAsync($"/api/pengendali/carian/{h1.CarianId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(pemilik).GetAsync($"/api/pengendali/carian/{h1.CarianId}")).StatusCode);

        var sejarah = await Operator(pencari).GetFromJsonAsync<List<CarianSejarah>>("/api/pengendali/carian", Json);
        Assert.Equal(3, sejarah!.Count);
        Assert.Equal(500, sejarah.Sum(s => s.CajSen));
        Assert.DoesNotContain(sejarah, s => s.NoKpBertopeng == kp);
    }

    [Fact]
    public async Task Bil_bulanan_dijana_untuk_bulan_yang_tamat_dan_ditanda_dibayar()
    {
        var pemilik = await SyarikatAsync();
        var pencari = await SyarikatAsync();
        var id = await DaftarOlehPengendaliAsync(pemilik, Kp(5));
        // Two charged searches last month, one free one.
        await SqlAsync<int>("""
            INSERT INTO pemandu.carian (masa, syarikat_id, pengguna, tujuan, pemandu_id, caj_sen) VALUES
              (date_trunc('month', now() AT TIME ZONE 'Asia/Kuala_Lumpur') AT TIME ZONE 'Asia/Kuala_Lumpur' - interval '3 days', @pencari, 'op', 'PENGAMBILAN', @id, 500),
              (date_trunc('month', now() AT TIME ZONE 'Asia/Kuala_Lumpur') AT TIME ZONE 'Asia/Kuala_Lumpur' - interval '2 days', @pencari, 'op', 'PENGAMBILAN', @id, 500),
              (date_trunc('month', now() AT TIME ZONE 'Asia/Kuala_Lumpur') AT TIME ZONE 'Asia/Kuala_Lumpur' - interval '2 days', @pencari, 'op', 'PENGAMBILAN', NULL, 0)
            """, new { pencari, id });
        var bulanLepas = DateTime.UtcNow.AddHours(8).AddMonths(-1).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var bulanIni = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/bil/jana", new JanaBilMasuk(bulanIni))).StatusCode);
        var jana = await Admin().PostAsJsonAsync("/api/pentadbiran/bil/jana", new JanaBilMasuk(bulanLepas));
        Assert.True(jana.IsSuccessStatusCode, await jana.Content.ReadAsStringAsync());
        var hasil = await jana.Content.ReadFromJsonAsync<HasilJanaBil>(Json);
        var bil = Assert.Single(hasil!.Bil, b => b.SyarikatId == pencari);
        Assert.Equal(2, bil.BilanganCarian);
        Assert.Equal(1000, bil.JumlahSen);
        Assert.StartsWith("ISPKP-STUB-", bil.RujukanGerbang);

        // Running again does not double-bill.
        var lagi = await (await Admin().PostAsJsonAsync("/api/pentadbiran/bil/jana", new JanaBilMasuk(bulanLepas))).Content.ReadFromJsonAsync<HasilJanaBil>(Json);
        Assert.Single(lagi!.Bil, b => b.SyarikatId == pencari);

        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync($"/api/pentadbiran/bil/{bil.Id}/bayar", new BayarBilMasuk(" "))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().PostAsJsonAsync($"/api/pentadbiran/bil/{bil.Id}/bayar", new BayarBilMasuk("RESIT-001"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin().PostAsync($"/api/pentadbiran/bil/{bil.Id}/batal", null)).StatusCode);

        var milik = await Operator(pencari).GetFromJsonAsync<JsonElement>("/api/pengendali/bil");
        Assert.Equal("DIBAYAR", milik.GetProperty("bil")[0].GetProperty("status").GetString());
    }

    // ---------- Modul Awam ----------

    [Fact]
    public async Task Semakan_qr_awam_tanpa_data_peribadi_dan_aduan_mengalir_ke_pegawai()
    {
        var syarikat = await SyarikatAsync();
        var kp = Kp(8);
        var id = await DaftarOlehPengendaliAsync(syarikat, kp, "Kamal bin Hassan");
        var kod = await SqlAsync<string>("SELECT kod_qr FROM pemandu.pemandu WHERE id = @id", new { id });
        var awam = factory.CreateClient();

        var semak = await awam.GetAsync($"/api/awam/pemandu/{kod}");
        Assert.Equal(HttpStatusCode.OK, semak.StatusCode);
        var teks = await semak.Content.ReadAsStringAsync();
        Assert.Contains("Kamal bin Hassan", teks);
        Assert.DoesNotContain(kp, teks);
        Assert.DoesNotContain("012-3456789", teks);
        Assert.Equal(HttpStatusCode.NotFound, (await awam.GetAsync("/api/awam/pemandu/kodtidakwujud1234567")).StatusCode);

        var salah = await awam.PostAsJsonAsync("/api/awam/aduan", new AduanAwamMasuk(null, null, "KELAKUAN", "Terlalu pendek", null, null, null, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, salah.StatusCode);
        var res = await awam.PostAsJsonAsync("/api/awam/aduan", new AduanAwamMasuk(kod, null, "PEMANDUAN_BAHAYA",
            "Pemandu memotong di garisan berkembar dan memandu laju.", DateTimeOffset.UtcNow.AddHours(-1), "Lebuhraya PLUS KM 120", "Aminah", "0198765432", "aminah@contoh.my", await BuktiUjian.DapatkanAsync(awam)));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var rujukan = (await res.Content.ReadFromJsonAsync<AduanDiterima>(Json))!.NoRujukan;

        Assert.Equal("BARU", (await awam.GetFromJsonAsync<StatusAduanAwam>($"/api/awam/aduan/{rujukan.ToLowerInvariant()}", Json))!.Status);

        // The operator sees it, without the complainant's contact details.
        var opTeks = await Operator(syarikat).GetStringAsync("/api/pengendali/aduan");
        Assert.Contains(rujukan, opTeks);
        Assert.DoesNotContain("0198765432", opTeks);

        var bppp = factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
        var senarai = await bppp.GetFromJsonAsync<HalamanAduan>($"/api/aduan?carian={rujukan}", Json);
        var aduanId = Assert.Single(senarai!.Aduan).Id;
        var penuh = await bppp.GetFromJsonAsync<AduanPenuh>($"/api/aduan/{aduanId}", Json);
        Assert.Equal("0198765432", penuh!.TelefonPengadu);
        Assert.Equal(id, penuh.PemanduId);

        Assert.Equal(HttpStatusCode.BadRequest, (await bppp.PutAsJsonAsync($"/api/aduan/{aduanId}", new KemasKiniAduanMasuk("SELESAI", null, "x", null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bppp.PutAsJsonAsync($"/api/aduan/{aduanId}", new KemasKiniAduanMasuk("SELESAI", true, "Pemandu diberi amaran bertulis.", "bppp"))).StatusCode);

        var selepas = await awam.GetFromJsonAsync<PemanduAwam>($"/api/awam/pemandu/{kod}", Json);
        Assert.Equal(1, selepas!.AduanBerasas);
        Assert.Equal(95, selepas.Skor);
        Assert.Equal("Pemandu diberi amaran bertulis.", (await awam.GetFromJsonAsync<StatusAduanAwam>($"/api/awam/aduan/{rujukan}", Json))!.CatatanPegawai);

        Assert.Equal(HttpStatusCode.Created, (await awam.PostAsJsonAsync("/api/awam/penilaian", new PenilaianMasuk(kod, null, 4, "Bas bersih", await BuktiUjian.DapatkanAsync(awam)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await awam.PostAsJsonAsync("/api/awam/penilaian", new PenilaianMasuk(kod, null, 6, null))).StatusCode);
        Assert.Equal(4, (await awam.GetFromJsonAsync<PemanduAwam>($"/api/awam/pemandu/{kod}", Json))!.PenilaianSyarikat!.Purata);

        // A re-issued card stops the old QR code working.
        Assert.Equal(HttpStatusCode.OK, (await Admin().PostAsync($"/api/pemandu/{id}/kod-qr", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await awam.GetAsync($"/api/awam/pemandu/{kod}")).StatusCode);
    }

    [Fact]
    public async Task Pengumuman_aktif_sahaja_dipaparkan_kepada_awam()
    {
        var tajuk = Unik("Notis ");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/pengumuman", new PengumumanMasuk(tajuk, "Isi notis", null, null))).StatusCode);
        var tersembunyi = Unik("Draf ");
        await Admin().PostAsJsonAsync("/api/pentadbiran/pengumuman", new PengumumanMasuk(tersembunyi, "Isi", null, null, false));
        var teks = await factory.CreateClient().GetStringAsync("/api/awam/pengumuman");
        Assert.Contains(tajuk, teks);
        Assert.DoesNotContain(tersembunyi, teks);
    }

    // ---------- External API v1 ----------

    [Fact]
    public async Task Api_luaran_untuk_sistem_agensi_dan_dicatat()
    {
        var syarikat = await SyarikatAsync();
        var kp = Kp(2); // PSV suspended
        await DaftarOlehPengendaliAsync(syarikat, kp);
        var agensi = factory.ClientAs("service-account-pmhs-agensi-ujian", [Peranan.SistemAgensi]);

        var s = await agensi.GetFromJsonAsync<StatusPemanduLuaran>($"/api/luaran/v1/pemandu/{kp}", Json);
        Assert.Equal("DIGANTUNG", s!.LesenPsv!.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await agensi.GetAsync($"/api/luaran/v1/pemandu/{Kp(1)}")).StatusCode);
        var p = await agensi.GetFromJsonAsync<PrestasiSyarikatLuaran>($"/api/luaran/v1/syarikat/{syarikat}/prestasi", Json);
        Assert.Equal(1, p!.BilanganPemandu);
        Assert.Equal(1, p.PemanduLesenPsvTidakSah);

        Assert.Equal(HttpStatusCode.Forbidden, (await Admin().GetAsync($"/api/luaran/v1/pemandu/{kp}")).StatusCode);
        Assert.True(await SqlAsync<long>("SELECT count(*) FROM integrasi.log_panggilan WHERE arah = 'MASUK' AND operasi = 'StatusPemandu'") >= 2);

        var openapi = await factory.CreateClient().GetStringAsync("/api/openapi/luaran-v1.json");
        Assert.Contains("/api/luaran/v1/pemandu/{noKp}", openapi);
        Assert.DoesNotContain("/api/pentadbiran", openapi);
    }
}
