using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

public sealed class TetapanDinamikTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task SqlAsync(string sql)
    {
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await ds.CreateCommand(sql).ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Migrasi_V0002a_berjalan_sebelum_V0003()
    {
        // V0003 seeds a parameter group into V0002a's table, so this only works when V0002a ran first.
        var senarai = await Admin().GetFromJsonAsync<List<Parameter>>("/api/pentadbiran/parameter");
        var p = senarai!.Single(x => x.Kunci == KunciParameter.RakamanSaatSebelum);
        Assert.Equal("Rakaman hentaman", p.NamaKumpulan);
    }

    [Fact]
    public async Task Parameter_dikumpul_dengan_nama_kumpulan()
    {
        var senarai = await Admin().GetFromJsonAsync<List<Parameter>>("/api/pentadbiran/parameter");
        var p = senarai!.Single(x => x.Kunci == KunciParameter.SelangMuatSemulaSaat);
        Assert.Equal("papan_pemuka", p.Kumpulan);
        Assert.Equal("Papan pemuka", p.NamaKumpulan);
        Assert.Equal(30m, p.NilaiPapar);
    }

    [Fact]
    public async Task Parameter_perpuluhan_disimpan_berskala()
    {
        // A later module adds a decimal setting with only a migration row.
        var kunci = $"ujian.kadar_{Guid.NewGuid():N}"[..30];
        await SqlAsync($"""
            INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala)
            VALUES ('{kunci}', 125, 0, 100000, 'RM/km', 'Kadar ujian', 2)
            """);

        var awal = (await Admin().GetFromJsonAsync<List<Parameter>>("/api/pentadbiran/parameter"))!.Single(x => x.Kunci == kunci);
        Assert.Equal(1.25m, awal.NilaiPapar);
        Assert.Equal("ujian", awal.NamaKumpulan); // no group row: falls back to the key prefix

        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{kunci}", new ParameterMasuk(2.5m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{kunci}", new ParameterMasuk(2.555m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{kunci}", new ParameterMasuk(1000.01m))).StatusCode);

        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        var tetapan = await ParameterSistem.BacaTetapanAsync(conn, default);
        Assert.Equal(2.5m, tetapan.Perpuluhan(kunci, 0));
        Assert.Equal(250, tetapan.Integer(kunci, 0));
        Assert.Equal(7.5m, tetapan.Perpuluhan("tiada.kunci", 7.5m));
    }

    [Fact]
    public async Task Parameter_pilihan_hanya_terima_nilai_tersenarai()
    {
        var kunci = $"ujian.asas_{Guid.NewGuid():N}"[..28];
        await SqlAsync($$"""
            INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, pilihan)
            VALUES ('{{kunci}}', 1, 1, 2, '', 'Asas bayaran', '{"1": "Km dirancang", "2": "Km sebenar"}')
            """);
        var p = (await Admin().GetFromJsonAsync<List<Parameter>>("/api/pentadbiran/parameter"))!.Single(x => x.Kunci == kunci);
        Assert.Equal("Km sebenar", p.Pilihan!["2"]);

        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{kunci}", new ParameterMasuk(2))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{kunci}", new ParameterMasuk(3))).StatusCode);
    }

    [Fact]
    public async Task Mod_kenderaan_boleh_ditambah_diubah_dan_dinyahaktif()
    {
        var kod = Unik("MOD_");
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/mod-kenderaan", new ModKenderaanMasuk(kod.ToLowerInvariant(), "Bas ujian", 60))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/mod-kenderaan", new ModKenderaanMasuk(kod, "Pendua", 60))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/mod-kenderaan", new ModKenderaanMasuk("x y", "Salah", 10))).StatusCode);

        // The new mode's default limit drives the overspeed rule.
        var syarikat = Unik("M-");
        var no = Unik("MV");
        await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(syarikat, "Syarikat Mod", null));
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, kod, null))).StatusCode);
        var telematik = factory.ClientAs("penyedia", [Peranan.SistemTelematik]);
        var res = await telematik.PostAsJsonAsync("/api/telematik/kedudukan",
            LajuBerterusan(no, syarikat, 65f));
        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("amaran").GetInt32());

        Assert.Equal(HttpStatusCode.OK,
            (await Admin().PutAsJsonAsync($"/api/pentadbiran/mod-kenderaan/{kod}", new ModKenderaanMasuk(kod, "Bas ujian", 60, Aktif: false))).StatusCode);
        var baru = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(Unik("MV"), syarikat, kod, null));
        Assert.Equal(HttpStatusCode.BadRequest, baru.StatusCode);

        var audit = await Admin().GetFromJsonAsync<JsonElement>($"/api/pentadbiran/audit?sasaran={kod}");
        Assert.Equal(2, audit.GetProperty("rekod").GetArrayLength());
    }

    [Fact]
    public async Task Tahap_kritikal_ikut_parameter()
    {
        var syarikat = Unik("K-");
        var no = Unik("KV");
        await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(syarikat, "Syarikat K", null));
        await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_EKSPRES", 80));
        Assert.Equal(HttpStatusCode.OK,
            (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameter.LajuKritikalLebihKmj}", new ParameterMasuk(10))).StatusCode);
        try
        {
            await factory.ClientAs("penyedia", [Peranan.SistemTelematik]).PostAsJsonAsync("/api/telematik/kedudukan",
                LajuBerterusan(no, syarikat, 91f));
            var a = (await Admin().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}"))!.Single();
            Assert.Equal("KRITIKAL", a.Tahap);
        }
        finally
        {
            await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameter.LajuKritikalLebihKmj}", new ParameterMasuk(30));
        }
    }

    [Fact]
    public async Task Senarai_kod_dibaca_semua_pengguna_dan_diubah_pentadbir_sahaja()
    {
        var operatorX = factory.ClientAs("op", [Peranan.PengendaliSyarikat], "SYK001");
        var kod = await operatorX.GetFromJsonAsync<List<ItemKod>>("/api/rujukan/kod/jenis_amaran");
        Assert.Contains(kod!, k => k.Kod == "LAJU_BERLEBIHAN");

        Assert.Equal(HttpStatusCode.Forbidden, (await operatorX.PutAsJsonAsync("/api/pentadbiran/kod/jenis_amaran/LAJU_BERLEBIHAN",
            new KodMasuk("LAJU_BERLEBIHAN", "X"))).StatusCode);

        // System-generated categories: labels editable, new codes refused.
        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync("/api/pentadbiran/kod/jenis_amaran/LAJU_BERLEBIHAN",
            new KodMasuk("LAJU_BERLEBIHAN", "Melebihi had laju", null, 5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/kod/jenis_amaran",
            new KodMasuk("BARU", "Baru"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin().PostAsJsonAsync("/api/pentadbiran/kod/tiada_kategori",
            new KodMasuk("A", "A"))).StatusCode);

        // A module-owned open category accepts new codes.
        await SqlAsync("INSERT INTO tadbir.kategori_kod (kod, nama, boleh_tambah) VALUES ('ujian_terbuka', 'Ujian', true) ON CONFLICT DO NOTHING");
        var kodBaru = Unik("K");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/kod/ujian_terbuka",
            new KodMasuk(kodBaru.ToLowerInvariant(), "Kod baru"))).StatusCode);
        var semua = await operatorX.GetFromJsonAsync<List<ItemKod>>("/api/rujukan/kod");
        Assert.Contains(semua!, k => k.Kategori == "ujian_terbuka" && k.Kod == kodBaru);
        Assert.Contains(semua!, k => k.Kod == "LAJU_BERLEBIHAN" && k.Nama == "Melebihi had laju");
    }

    [Fact]
    public async Task Selang_muat_semula_dihantar_kepada_skrin()
    {
        var pegawai = factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
        Assert.Equal(30, (await pegawai.GetFromJsonAsync<PapanPemukaData>("/api/papan-pemuka"))!.SelangSaat);
        var paparan = await factory.ClientAs("op", [Peranan.PengendaliSyarikat], "SYK001").GetFromJsonAsync<JsonElement>("/api/rujukan/paparan");
        Assert.Equal(30, paparan.GetProperty("selangMuatSemulaSaat").GetInt32());
    }

    // Overspeed must last amaran.tempoh_laju_berterusan_saat (10 s) before it raises an alert.
    private static KedudukanMasuk[] LajuBerterusan(string no, string syarikat, float laju)
    {
        var kini = DateTimeOffset.UtcNow;
        return
        [
            new KedudukanMasuk(kini.AddSeconds(-15), no, syarikat, 3.1, 101.6, laju, 0f),
            new KedudukanMasuk(kini, no, syarikat, 3.1001, 101.6, laju, 0f),
        ];
    }
}
