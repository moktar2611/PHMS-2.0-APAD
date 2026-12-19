using System.Diagnostics;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Integrasi;

// ---------------------------------------------------------------------------------------------
// Agency connectors (SF-API, proposal s.5.3 "Integrasi"). Each agency sits behind an interface so the real
// connector can replace the stub without touching callers. Only STUB implementations exist today: APAD still
// has to arrange access and interface specs with JPJ (MySIKAP), PDRM, AADK and the payment side (iSPKP/iGFMAS).
// ---------------------------------------------------------------------------------------------

/// <summary>A licence as MySIKAP reports it. Jenis: CDL, PSV or GDL. Status: SAH, TAMAT, DIGANTUNG, DIBATALKAN.</summary>
public sealed record LesenAgensi(string Jenis, string Kelas, DateOnly? TarikhLuput, string Status);

/// <summary>A summons (PDRM) or screening result (AADK). PMHS reads status only; it never runs a screening.</summary>
public sealed record RekodAgensi(DateOnly Tarikh, string? Rujukan, string Keputusan, string? Keterangan);

public sealed record BilUntukGerbang(string NoBil, string SyarikatId, string NamaSyarikat, DateOnly Bulan, int BilanganCarian, int JumlahSen);

/// <summary>Common part of every connector: a code for the status page and a cheap reachability check.</summary>
public interface ISambunganAgensi
{
    /// <summary>MYSIKAP, PDRM, AADK or ISPKP. Stored in integrasi.log_panggilan.sistem.</summary>
    string Kod { get; }

    string Nama { get; }

    /// <summary>True when this is the built-in stub rather than a real agency link.</summary>
    bool Stub { get; }

    Task UjiCapaianAsync(CancellationToken ct);
}

/// <summary>JPJ MySIKAP: PSV/GDL/CDL licence status.</summary>
public interface IMySikap : ISambunganAgensi
{
    Task<IReadOnlyList<LesenAgensi>> SemakLesenAsync(string noKp, CancellationToken ct);
}

/// <summary>PDRM: outstanding and settled traffic summonses.</summary>
public interface IPdrm : ISambunganAgensi
{
    Task<IReadOnlyList<RekodAgensi>> SemakSamanAsync(string noKp, CancellationToken ct);
}

/// <summary>AADK: drug screening status reports (LULUS / GAGAL).</summary>
public interface IAadk : ISambunganAgensi
{
    Task<IReadOnlyList<RekodAgensi>> SemakSaringanAsync(string noKp, CancellationToken ct);
}

/// <summary>iSPKP / iGFMAS: sends a monthly search bill and returns the gateway's reference.</summary>
public interface IGerbangBayaran : ISambunganAgensi
{
    Task<string> HantarBilAsync(BilUntukGerbang bil, CancellationToken ct);
}

public sealed class TetapanIntegrasi
{
    /// <summary>Per-call timeout. Keeps a slow agency from breaking the 5 s response target.</summary>
    public int TamatMasaSaat { get; set; } = 4;

    /// <summary>Stub systems that should fail, to demo and test the "agency unavailable" path (e.g. ["PDRM"]).</summary>
    public string[] StubGagal { get; set; } = [];
}

public sealed class AgensiTidakTersediaException(string sistem, string mesej, Exception? inner = null)
    : Exception($"{sistem}: {mesej}", inner)
{
    public string Sistem { get; } = sistem;
}

/// <summary>
/// Runs every agency call with a timeout and writes one row to integrasi.log_panggilan (no IC numbers, the driver
/// id at most). Failures come back as <see cref="AgensiTidakTersediaException"/> so callers can fall back to the
/// last stored data.
/// </summary>
public sealed class PencatatIntegrasi(NpgsqlDataSource db, TetapanIntegrasi tetapan, ILogger<PencatatIntegrasi> log)
{
    public async Task<T> PanggilAsync<T>(string sistem, string operasi, Guid? pemanduId, Func<CancellationToken, Task<T>> panggilan, CancellationToken ct)
    {
        using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
        had.CancelAfter(TimeSpan.FromSeconds(tetapan.TamatMasaSaat));
        var jam = Stopwatch.StartNew();
        try
        {
            var hasil = await panggilan(had.Token);
            await CatatAsync("KELUAR", sistem, operasi, true, jam.ElapsedMilliseconds, null, null, pemanduId);
            return hasil;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var mesej = e is OperationCanceledException ? $"tiada jawapan dalam {tetapan.TamatMasaSaat} s" : e.Message;
            log.LogWarning(e, "Agency call {Sistem}/{Operasi} failed", sistem, operasi);
            await CatatAsync("KELUAR", sistem, operasi, false, jam.ElapsedMilliseconds, null, mesej, pemanduId);
            throw new AgensiTidakTersediaException(sistem, mesej, e);
        }
    }

    public async Task CatatAsync(string arah, string sistem, string operasi, bool berjaya, long tempohMs, int? kodStatus, string? ralat, Guid? pemanduId)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(CancellationToken.None);
            await conn.ExecuteAsync("""
                INSERT INTO integrasi.log_panggilan (arah, sistem, operasi, berjaya, tempoh_ms, kod_status, ralat, pemandu_id)
                VALUES (@arah, @sistem, @operasi, @berjaya, @tempohMs, @kodStatus, @ralat, @pemanduId)
                """, new { arah, sistem, operasi, berjaya, tempohMs = (int)Math.Min(tempohMs, int.MaxValue), kodStatus, ralat = ralat is { Length: > 500 } ? ralat[..500] : ralat, pemanduId });
        }
        catch (NpgsqlException e)
        {
            // The call log must never break the business call.
            log.LogError(e, "Could not write integrasi.log_panggilan");
        }
    }
}

// ---------------------------------------------------------------------------------------------
// STUBS. Deterministic from the IC number's last digit so demos and tests are repeatable:
//   MySIKAP PSV: 0 = no PSV, 1 = expired, 2 = suspended, otherwise valid. GDL for 4, 6, 8.
//   PDRM: 3 and 7 have one unpaid summons; 5 has one settled summons.
//   AADK: 9 = last screening GAGAL, 0 = no screening on record, otherwise LULUS.
// ---------------------------------------------------------------------------------------------

public abstract class StubAgensi(TetapanIntegrasi tetapan) : ISambunganAgensi
{
    public abstract string Kod { get; }

    public abstract string Nama { get; }

    public bool Stub => true;

    protected static DateOnly Hari(int tambahHari) => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)).AddDays(tambahHari);

    protected static int Digit(string noKp) => noKp[^1] - '0';

    protected void GagalJikaDiminta()
    {
        if (tetapan.StubGagal.Contains(Kod, StringComparer.OrdinalIgnoreCase))
            throw new HttpRequestException($"{Kod} (stub) disetkan gagal dalam Integrasi:StubGagal");
    }

    public Task UjiCapaianAsync(CancellationToken ct)
    {
        GagalJikaDiminta();
        return Task.CompletedTask;
    }
}

public sealed class StubMySikap(TetapanIntegrasi t) : StubAgensi(t), IMySikap
{
    public override string Kod => "MYSIKAP";

    public override string Nama => "JPJ MySIKAP (lesen PSV/GDL)";

    public Task<IReadOnlyList<LesenAgensi>> SemakLesenAsync(string noKp, CancellationToken ct)
    {
        GagalJikaDiminta();
        var d = Digit(noKp);
        var lesen = new List<LesenAgensi> { new("CDL", "D", Hari(900 + d * 10), "SAH") };
        switch (d)
        {
            case 0: break;
            case 1: lesen.Add(new("PSV", "", Hari(-30), "TAMAT")); break;
            case 2: lesen.Add(new("PSV", "", Hari(200), "DIGANTUNG")); break;
            default: lesen.Add(new("PSV", "", Hari(60 + d * 40), "SAH")); break;
        }
        if (d is 4 or 6 or 8) lesen.Add(new("GDL", "E", Hari(400), "SAH"));
        return Task.FromResult<IReadOnlyList<LesenAgensi>>(lesen);
    }
}

public sealed class StubPdrm(TetapanIntegrasi t) : StubAgensi(t), IPdrm
{
    public override string Kod => "PDRM";

    public override string Nama => "PDRM (rekod saman)";

    public Task<IReadOnlyList<RekodAgensi>> SemakSamanAsync(string noKp, CancellationToken ct)
    {
        GagalJikaDiminta();
        IReadOnlyList<RekodAgensi> r = Digit(noKp) switch
        {
            3 or 7 => [new(Hari(-45), $"PDRM-STUB-{noKp[^4..]}", "BELUM_SELESAI", "Melebihi had laju (stub)")],
            5 => [new(Hari(-300), $"PDRM-STUB-{noKp[^4..]}", "SELESAI", "Tidak memakai tali pinggang keledar (stub)")],
            _ => [],
        };
        return Task.FromResult(r);
    }
}

public sealed class StubAadk(TetapanIntegrasi t) : StubAgensi(t), IAadk
{
    public override string Kod => "AADK";

    public override string Nama => "AADK (status saringan dadah)";

    public Task<IReadOnlyList<RekodAgensi>> SemakSaringanAsync(string noKp, CancellationToken ct)
    {
        GagalJikaDiminta();
        IReadOnlyList<RekodAgensi> r = Digit(noKp) switch
        {
            0 => [],
            9 => [new(Hari(-20), $"AADK-STUB-{noKp[^4..]}", "GAGAL", "Saringan air kencing (stub)")],
            _ => [new(Hari(-60), $"AADK-STUB-{noKp[^4..]}", "LULUS", "Saringan air kencing (stub)")],
        };
        return Task.FromResult(r);
    }
}

public sealed class StubGerbangBayaran(TetapanIntegrasi t) : StubAgensi(t), IGerbangBayaran
{
    public override string Kod => "ISPKP";

    public override string Nama => "iSPKP / iGFMAS (bil carian)";

    public Task<string> HantarBilAsync(BilUntukGerbang bil, CancellationToken ct)
    {
        GagalJikaDiminta();
        return Task.FromResult($"ISPKP-STUB-{bil.NoBil}");
    }
}
