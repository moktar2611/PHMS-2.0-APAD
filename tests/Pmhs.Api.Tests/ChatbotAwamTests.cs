using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;
using Pmhs.Api.PembantuAi;

namespace Pmhs.Api.Tests;

public sealed class ChatbotAwamTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public async ValueTask InitializeAsync()
    {
        factory.Llm.SetSemula();
        // Every test client is the same visitor (no client IP in the test server), so per-visitor limits are lifted here
        // and tested on their own below.
        await SqlAsync("UPDATE tadbir.parameter SET nilai = maksimum WHERE kunci IN ('llm_awam.had_seminit_pelawat', 'llm_awam.had_sehari_pelawat')");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private HttpClient Awam() => factory.CreateClient();

    private HttpClient Admin() => factory.ClientAs("pentadbir-awam", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..8]}";

    private async Task SqlAsync(string sql, object? param = null)
    {
        _ = factory.Server; // starting the API applies the migrations
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        await conn.ExecuteAsync(sql, param);
    }

    private async Task<T> SkalarAsync<T>(string sql, object? param = null)
    {
        _ = factory.Server;
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        return await conn.ExecuteScalarAsync<T>(sql, param) ?? throw new InvalidOperationException("tiada nilai");
    }

    private async Task DenganParameterAsync(string kunci, int nilai, Func<Task> ujian)
    {
        var asal = await SkalarAsync<int>("SELECT nilai FROM tadbir.parameter WHERE kunci = @kunci", new { kunci });
        await SqlAsync("UPDATE tadbir.parameter SET nilai = @nilai WHERE kunci = @kunci", new { kunci, nilai });
        try
        {
            await ujian();
        }
        finally
        {
            await SqlAsync("UPDATE tadbir.parameter SET nilai = @asal WHERE kunci = @kunci", new { kunci, asal });
        }
    }

    private sealed record Peristiwa(string Nama, JsonElement Data);

    private static async Task<(HttpResponseMessage Res, List<Peristiwa> Peristiwa)> TanyaAsync(HttpClient c, string mesej, Guid? sesiId = null,
        string bahasa = "ms", string saluran = "PORTAL")
    {
        var res = await c.PostAsJsonAsync("/api/awam/sembang", new { sesiId, mesej, bahasa, saluran });
        var senarai = new List<Peristiwa>();
        if (res.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            foreach (var blok in (await res.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var baris = blok.Split('\n');
                var nama = baris.First(b => b.StartsWith("event: ", StringComparison.Ordinal))[7..];
                var data = baris.First(b => b.StartsWith("data: ", StringComparison.Ordinal))[6..];
                senarai.Add(new Peristiwa(nama, JsonDocument.Parse(data).RootElement.Clone()));
            }
        }
        return (res, senarai);
    }

    private static string Kandungan(JsonNode permintaan, string peranan) =>
        string.Join("\n", permintaan["messages"]!.AsArray().Where(m => m!["role"]!.GetValue<string>() == peranan).Select(m => m!["content"]!.GetValue<string>()));

    private static Guid Sesi(List<Peristiwa> ev) => ev.Single(e => e.Nama == "mula").Data.GetProperty("sesiId").GetGuid();

    private static async Task<string> KodAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("kod").GetString()!;

    // ---------- Unit ----------

    [Fact]
    public void Jawapan_serentak_dihadkan()
    {
        var p = new PengawalAwam(new ConfigurationBuilder().Build());
        Assert.True(p.CubaMasuk(2));
        Assert.True(p.CubaMasuk(2));
        Assert.False(p.CubaMasuk(2));
        Assert.Equal(2, p.Berjalan);
        p.Keluar();
        Assert.True(p.CubaMasuk(2));
    }

    // ---------- Visitor ----------

    [Fact]
    public async Task Status_awam_tanpa_log_masuk_dalam_dua_bahasa()
    {
        var ms = await Awam().GetFromJsonAsync<StatusChatbotAwam>("/api/awam/sembang/status", Json);
        Assert.NotNull(ms);
        Assert.True(ms.Aktif);
        Assert.True(ms.PaparPortal);
        Assert.Equal("ms", ms.Bahasa);
        Assert.Contains("Tanya APAD", ms.Salam, StringComparison.Ordinal);
        Assert.NotEmpty(ms.Cadangan);
        var en = await Awam().GetFromJsonAsync<StatusChatbotAwam>("/api/awam/sembang/status?bahasa=en", Json);
        Assert.StartsWith("Hello", en!.Salam, StringComparison.Ordinal);
        Assert.Contains(en.Cadangan, c => c.StartsWith("How", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pelawat_bertanya_dengan_rujukan_awam_sahaja_dan_data_peribadi_disamarkan()
    {
        var kataAwam = Unik("katawam");
        var kataDalaman = Unik("katadalam");
        await SqlAsync("""
            WITH d AS (INSERT INTO ai.dokumen (tajuk, kandungan, awam, dicipta_oleh, dikemas_kini_oleh)
                       VALUES ('Dokumen awam ujian', 'Maklumat awam ' || @kataAwam || ' untuk orang ramai.', true, 'ujian', 'ujian') RETURNING id)
            INSERT INTO ai.petikan (dokumen_id, urutan, teks) SELECT id, 1, 'Maklumat awam ' || @kataAwam || ' untuk orang ramai.' FROM d;
            WITH d AS (INSERT INTO ai.dokumen (tajuk, kandungan, awam, dicipta_oleh, dikemas_kini_oleh)
                       VALUES ('SOP dalaman ujian', 'Rahsia dalaman ' || @kataDalaman || ' untuk pegawai sahaja.', false, 'ujian', 'ujian') RETURNING id)
            INSERT INTO ai.petikan (dokumen_id, urutan, teks) SELECT id, 1, 'Rahsia dalaman ' || @kataDalaman || ' untuk pegawai sahaja.' FROM d;
            """, new { kataAwam, kataDalaman });

        var (res, ev) = await TanyaAsync(Awam(), $"Apa itu {kataAwam} dan {kataDalaman}? KP saya 900101-14-5678, telefon 012-3456789.");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(["mula", "token", "tamat"], ev.Select(e => e.Nama).Distinct());
        var sesi = Sesi(ev);
        Assert.Contains(ev.Single(e => e.Nama == "mula").Data.GetProperty("rujukan").EnumerateArray(),
            r => r.GetProperty("tajuk").GetString() == "Dokumen awam ujian");

        var sistem = Kandungan(factory.Llm.Terakhir, "system");
        Assert.Contains("Tanya APAD", sistem, StringComparison.Ordinal);
        Assert.Contains(kataAwam, sistem, StringComparison.Ordinal);
        Assert.DoesNotContain(kataDalaman + " untuk pegawai", sistem, StringComparison.Ordinal);
        Assert.Contains("jawab dalam Bahasa Melayu", sistem, StringComparison.Ordinal);
        var pengguna = Kandungan(factory.Llm.Terakhir, "user");
        Assert.Contains("[NO-KP]", pengguna, StringComparison.Ordinal);
        Assert.Contains("[TELEFON]", pengguna, StringComparison.Ordinal);
        Assert.DoesNotContain("900101", pengguna, StringComparison.Ordinal);

        Assert.Equal(2, await SkalarAsync<long>("SELECT count(*) FROM ai.mesej_awam WHERE sesi_id = @sesi", new { sesi }));
        Assert.Equal(0, await SkalarAsync<long>("SELECT count(*) FROM ai.mesej_awam WHERE sesi_id = @sesi AND kandungan LIKE '%900101%'", new { sesi }));
        var pelawat = await SkalarAsync<string>("SELECT pelawat FROM ai.sesi_awam WHERE id = @sesi", new { sesi });
        Assert.Matches("^awam:[0-9a-f]{24}$", pelawat);
        Assert.Equal(pelawat, await SkalarAsync<string>(
            "SELECT pengguna FROM ai.log_panggilan WHERE rujukan = @r", new { r = $"sesi-awam:{sesi}" }));

        // The second question carries the first turn as context, in the same session.
        var (res2, ev2) = await TanyaAsync(Awam(), "Terima kasih, boleh terangkan lagi?", sesi);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        Assert.Equal(sesi, Sesi(ev2));
        Assert.Equal(4, factory.Llm.Terakhir["messages"]!.AsArray().Count); // system, earlier question and answer, new question
    }

    [Fact]
    public async Task Bahasa_inggeris_dan_pejabat_apad_dicari()
    {
        var (res, _) = await TanyaAsync(Awam(), "Where is the APAD office in Pulau Pinang?", bahasa: "en");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var sistem = Kandungan(factory.Llm.Terakhir, "system");
        Assert.Contains("answer in English", sistem, StringComparison.Ordinal);
        Assert.Contains("Pejabat APAD: APAD Wilayah Utara (Pulau Pinang)", sistem, StringComparison.Ordinal);
        Assert.Contains("04-332 5210", sistem, StringComparison.Ordinal); // office phone numbers in references are not masked
    }

    [Fact]
    public async Task Status_aduan_dimasukkan_apabila_nombor_rujukan_ditaip()
    {
        var res = await Awam().PostAsJsonAsync("/api/awam/aduan", new AduanAwamMasuk(null, "WXY1234", "TAMBANG",
            "Pemandu teksi mengenakan tambang lebih tinggi daripada meter.", DateTimeOffset.UtcNow.AddHours(-2), "KL Sentral", null, null, null,
            await BuktiUjian.DapatkanAsync(Awam())));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var rujukan = (await res.Content.ReadFromJsonAsync<AduanDiterima>(Json))!.NoRujukan;
        await SqlAsync("UPDATE pemandu.aduan SET status = 'DALAM_SIASATAN', catatan_pegawai = 'Sedang disemak. Hubungi 03-1234 5678.' WHERE no_rujukan = @rujukan",
            new { rujukan });

        var (r, ev) = await TanyaAsync(Awam(), $"Apa status aduan saya {rujukan.ToLowerInvariant()}?");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var sistem = Kandungan(factory.Llm.Terakhir, "system");
        Assert.Contains($"Status aduan {rujukan}", sistem, StringComparison.Ordinal);
        Assert.Contains("DALAM_SIASATAN (pegawai APAD sedang menyiasat)", sistem, StringComparison.Ordinal);
        Assert.Contains("Hubungi [TELEFON]", sistem, StringComparison.Ordinal);
        var data = ev.Single(e => e.Nama == "mula").Data.GetProperty("data").EnumerateArray().Single();
        Assert.Equal("ADUAN", data.GetProperty("jenis").GetString());
        Assert.Equal($"/awam/aduan/status?rujukan={rujukan}", data.GetProperty("pautan").GetString());

        await TanyaAsync(Awam(), "Status ADU-000000-ZZZZZZ?");
        Assert.Contains("Tiada aduan dengan nombor rujukan ADU-000000-ZZZZZZ", Kandungan(factory.Llm.Terakhir, "system"), StringComparison.Ordinal);

        await DenganParameterAsync(KunciLlmAwam.DataAduan, 0, async () =>
        {
            await TanyaAsync(Awam(), $"Status {rujukan}?");
            Assert.DoesNotContain($"Status aduan {rujukan}", Kandungan(factory.Llm.Terakhir, "system"), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Hentian_dan_notis_perjalanan_dimasukkan()
    {
        var kod = Unik("H").ToUpperInvariant();
        var nama = "Hentian Ujian " + kod;
        var kataNotis = Unik("lencongan");
        await SqlAsync("""
            INSERT INTO bas.hentian (kod, nama, lokasi) VALUES (@kod, @nama, ST_MakePoint(101.69, 3.14)::geography);
            INSERT INTO jp.notis (jenis, tajuk, isi, mula, dicipta_oleh)
            VALUES ('GANGGUAN', 'Jalan ditutup ' || @kataNotis, 'Bas melalui ' || @kataNotis || ' sehingga kerja jalan siap.', now() - interval '1 hour', 'ujian');
            """, new { kod, nama, kataNotis });

        await TanyaAsync(Awam(), $"Bila bas seterusnya di {nama.ToLowerInvariant()}?");
        var sistem = Kandungan(factory.Llm.Terakhir, "system");
        Assert.Contains($"Bas seterusnya di {nama}", sistem, StringComparison.Ordinal);
        Assert.Contains("Tiada bas dijadualkan", sistem, StringComparison.Ordinal);

        await TanyaAsync(Awam(), $"Kenapa ada {kataNotis}?");
        Assert.Contains("Notis perjalanan: Jalan ditutup " + kataNotis, Kandungan(factory.Llm.Terakhir, "system"), StringComparison.Ordinal);

        await DenganParameterAsync(KunciLlmAwam.DataKetibaan, 0, async () =>
        {
            await TanyaAsync(Awam(), $"Bas di {kod}?");
            Assert.DoesNotContain("Bas seterusnya di", Kandungan(factory.Llm.Terakhir, "system"), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Suis_dan_saluran_mematikan_chatbot_dengan_teks_pentadbir()
    {
        await DenganParameterAsync(KunciLlmAwam.Aktif, 0, async () =>
        {
            var status = await Awam().GetFromJsonAsync<StatusChatbotAwam>("/api/awam/sembang/status", Json);
            Assert.False(status!.Aktif);
            Assert.False(status.PaparPortal);
            var (res, _) = await TanyaAsync(Awam(), "Helo");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.Equal("DIMATIKAN", await KodAsync(res));
        });
        await DenganParameterAsync(KunciLlmAwam.PaparAplikasi, 0, async () =>
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await TanyaAsync(Awam(), "Helo", saluran: "APLIKASI")).Res.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await TanyaAsync(Awam(), "Helo", saluran: "PORTAL")).Res.StatusCode);
        });
        await SqlAsync("UPDATE ai.kegunaan SET aktif = false WHERE kod = 'SEMBANG_AWAM'");
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await TanyaAsync(Awam(), "Helo")).Res.StatusCode);
        }
        finally
        {
            await SqlAsync("UPDATE ai.kegunaan SET aktif = true WHERE kod = 'SEMBANG_AWAM'");
        }
    }

    [Fact]
    public async Task Had_harian_dan_had_perbualan()
    {
        // All-visitor daily budget: fill it with other visitors' calls.
        var semua = await SkalarAsync<long>("SELECT count(*) FROM ai.log_panggilan WHERE kegunaan = 'SEMBANG_AWAM' AND masa > now() - interval '1 day'");
        await DenganParameterAsync(KunciLlmAwam.HadSehariSemua, (int)Math.Max(10, semua), async () =>
        {
            await SqlAsync("""
                INSERT INTO ai.log_panggilan (kegunaan, pengguna, status) SELECT 'SEMBANG_AWAM', 'awam:lain' || g, 'OK' FROM generate_series(1, 10) g
                """);
            var (res, _) = await TanyaAsync(Awam(), "Helo");
            Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
            Assert.Equal("SIBUK", await KodAsync(res));
            await SqlAsync("DELETE FROM ai.log_panggilan WHERE pengguna LIKE 'awam:lain%'");
        });

        await DenganParameterAsync(KunciLlmAwam.MesejSesiMaks, 2, async () =>
        {
            var (_, ev) = await TanyaAsync(Awam(), "Soalan satu");
            var sesi = Sesi(ev);
            Assert.Equal(HttpStatusCode.OK, (await TanyaAsync(Awam(), "Soalan dua", sesi)).Res.StatusCode);
            var (res3, _) = await TanyaAsync(Awam(), "Soalan tiga", sesi);
            Assert.Equal(HttpStatusCode.Conflict, res3.StatusCode);
            Assert.Equal("SESI_PENUH", await KodAsync(res3));
        });

        await DenganParameterAsync(KunciLlmAwam.PanjangMesejMaks, 50, async () =>
            Assert.Equal(HttpStatusCode.BadRequest, (await TanyaAsync(Awam(), new string('a', 51))).Res.StatusCode));
    }

    [Fact]
    public async Task Maklum_balas_dan_semakan_pentadbir()
    {
        var (_, ev) = await TanyaAsync(Awam(), "Bagaimana membuat aduan?");
        var sesi = Sesi(ev);
        var mesejId = ev.Single(e => e.Nama == "tamat").Data.GetProperty("mesejId").GetInt64();

        Assert.Equal(HttpStatusCode.NotFound, (await Awam().PostAsJsonAsync("/api/awam/sembang/maklum-balas",
            new MaklumBalasAwamMasuk(Guid.NewGuid(), mesejId, -1, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Awam().PostAsJsonAsync("/api/awam/sembang/maklum-balas",
            new MaklumBalasAwamMasuk(sesi, mesejId, 5, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Awam().PostAsJsonAsync("/api/awam/sembang/maklum-balas",
            new MaklumBalasAwamMasuk(sesi, mesejId, -1, "Tidak membantu. E-mel saya ali@contoh.my"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("bppp-awam", [Peranan.PegawaiBppp]).GetAsync("/api/pentadbiran/ai/awam/sesi")).StatusCode);
        var senarai = await Admin().GetFromJsonAsync<List<SesiAwamRingkas>>("/api/pentadbiran/ai/awam/sesi?maklumBalas=negatif", Json);
        var baris = Assert.Single(senarai!, s => s.Id == sesi);
        Assert.Equal(1, baris.Negatif);
        Assert.Equal("Bagaimana membuat aduan?", baris.SoalanPertama);
        var butiran = await Admin().GetFromJsonAsync<ButiranSesiAwam>($"/api/pentadbiran/ai/awam/sesi/{sesi}", Json);
        var jawapan = butiran!.Mesej.Single(m => m.Id == mesejId);
        Assert.Equal(-1, jawapan.MaklumBalas);
        Assert.Equal("Tidak membantu. E-mel saya [E-MEL]", jawapan.Ulasan);

        var ringkasan = await Admin().GetFromJsonAsync<RingkasanChatbotAwam>("/api/pentadbiran/ai/awam/ringkasan", Json);
        Assert.True(ringkasan!.Soalan >= 1);
        Assert.True(ringkasan.Negatif >= 1);
    }

    [Fact]
    public async Task Teks_dan_cadangan_disunting_pentadbir()
    {
        // The greeting is shared by the whole class, so the seeded text is put back whatever the test order.
        var asal = (await Admin().GetFromJsonAsync<List<TeksAwam>>("/api/pentadbiran/ai/awam/teks", Json))!.Single(t => t.Kunci == "SALAM");
        try
        {
            var salam = Unik("Selamat datang ke Tanya APAD ");
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync("/api/pentadbiran/ai/awam/teks/SALAM", new TeksAwamMasuk("x", "y"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Admin().PutAsJsonAsync("/api/pentadbiran/ai/awam/teks/LAIN", new TeksAwamMasuk("abc", "abc"))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Admin().PutAsJsonAsync("/api/pentadbiran/ai/awam/teks/SALAM",
                new TeksAwamMasuk(salam, "Welcome to Tanya APAD"))).StatusCode);

            var cipta = await Admin().PostAsJsonAsync("/api/pentadbiran/ai/awam/cadangan", new CadanganAwamMasuk("Berapa tambang teksi?", "What is the taxi fare?", 1, true));
            Assert.Equal(HttpStatusCode.Created, cipta.StatusCode);
            var id = (await cipta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

            var senaraiCadangan = await Admin().GetFromJsonAsync<List<CadanganAwam>>("/api/pentadbiran/ai/awam/cadangan", Json);
            Assert.Contains(senaraiCadangan!, c => c.Id == id && c.Susunan == 1);
            var senaraiTeks = await Admin().GetFromJsonAsync<List<TeksAwam>>("/api/pentadbiran/ai/awam/teks", Json);
            Assert.Equal(["SALAM", "PENAFIAN", "DIMATIKAN", "SIBUK"], senaraiTeks!.Select(t => t.Kunci));

            var status = await Awam().GetFromJsonAsync<StatusChatbotAwam>("/api/awam/sembang/status", Json);
            Assert.Equal(salam, status!.Salam);
            Assert.Equal("Berapa tambang teksi?", status.Cadangan[0]);

            Assert.Equal(HttpStatusCode.NoContent, (await Admin().PutAsJsonAsync($"/api/pentadbiran/ai/awam/cadangan/{id}",
                new CadanganAwamMasuk("Berapa tambang teksi?", "What is the taxi fare?", 1, false))).StatusCode);
            status = await Awam().GetFromJsonAsync<StatusChatbotAwam>("/api/awam/sembang/status", Json);
            Assert.DoesNotContain("Berapa tambang teksi?", status!.Cadangan);
            Assert.Equal(HttpStatusCode.NoContent, (await Admin().DeleteAsync($"/api/pentadbiran/ai/awam/cadangan/{id}")).StatusCode);
            Assert.Equal(1, await SkalarAsync<long>("SELECT count(*) FROM tadbir.log_audit WHERE tindakan = 'CADANGAN_CHATBOT_AWAM_DIPADAM' AND sasaran = @s",
                new { s = id.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        }
        finally
        {
            await Admin().PutAsJsonAsync("/api/pentadbiran/ai/awam/teks/SALAM", new TeksAwamMasuk(asal.TeksMs, asal.TeksEn));
        }
    }

    [Fact]
    public async Task Dokumen_ditanda_awam_dan_uji_arahan_chatbot_awam()
    {
        var kata = Unik("dokawam");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/ai/dokumen",
            new DokumenAiMasuk("Panduan tambang ujian", null, $"Tambang {kata} ialah contoh untuk ujian chatbot awam.", true, Awam: true));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var senarai = await Admin().GetFromJsonAsync<List<DokumenAi>>("/api/pentadbiran/ai/dokumen", Json);
        Assert.True(senarai!.Single(d => d.Tajuk == "Panduan tambang ujian").Awam);

        var uji = await Admin().PostAsJsonAsync("/api/pentadbiran/ai/uji", new UjianAiMasuk(KodKegunaan.SembangAwam, $"Apa {kata}?", "en"));
        Assert.Equal(HttpStatusCode.OK, uji.StatusCode);
        var hasil = await uji.Content.ReadFromJsonAsync<HasilUjianAi>(Json);
        Assert.Contains(kata, hasil!.ArahanDihantar, StringComparison.Ordinal);
        Assert.Contains("answer in English", hasil.ArahanDihantar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Teks_tidak_disimpan_jika_dimatikan_dan_sesi_lama_dibersihkan()
    {
        await DenganParameterAsync(KunciLlmAwam.SimpanTeks, 0, async () =>
        {
            var (_, ev) = await TanyaAsync(Awam(), "Soalan yang tidak disimpan");
            var sesi = Sesi(ev);
            Assert.Equal(0, await SkalarAsync<long>("SELECT count(*) FROM ai.mesej_awam WHERE sesi_id = @sesi AND kandungan <> ''", new { sesi }));
            Assert.Equal(2, await SkalarAsync<long>("SELECT count(*) FROM ai.mesej_awam WHERE sesi_id = @sesi", new { sesi }));
        });

        var lama = await SkalarAsync<Guid>("INSERT INTO ai.sesi_awam (saluran, pelawat, dikemas_kini_pada) VALUES ('PORTAL', 'awam:x', now() - interval '400 days') RETURNING id");
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        Assert.True(await PerkhidmatanPembantuAi.BersihkanAwamAsync(conn, CancellationToken.None) >= 1);
        Assert.Equal(0, await SkalarAsync<long>("SELECT count(*) FROM ai.sesi_awam WHERE id = @lama", new { lama }));
    }

    [Fact]
    public async Task Ralat_model_diberi_mesej_mesra_kepada_pelawat()
    {
        factory.Llm.Ralat = HttpStatusCode.InternalServerError;
        var (res, ev) = await TanyaAsync(Awam(), "Helo");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var ralat = ev.Single(e => e.Nama == "ralat").Data.GetProperty("mesej").GetString();
        Assert.StartsWith("Maaf", ralat, StringComparison.Ordinal);
        Assert.DoesNotContain("500", ralat, StringComparison.Ordinal);
    }
}
