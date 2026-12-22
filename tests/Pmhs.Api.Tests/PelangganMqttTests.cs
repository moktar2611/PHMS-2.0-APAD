using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>The API plus a real Mosquitto broker.</summary>
public sealed class ApiFactoryMqtt : ApiFactory
{
    private readonly IContainer _broker = new ContainerBuilder("eclipse-mosquitto:2.0.23")
        .WithPortBinding(1883, true)
        .WithCommand("mosquitto", "-c", "/mosquitto-no-auth.conf")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1883))
        .Build();

    public string HosBroker => _broker.Hostname;
    public int PortBroker => _broker.GetMappedPublicPort(1883);

    public override async ValueTask InitializeAsync()
    {
        await Task.WhenAll(base.InitializeAsync().AsTask(), _broker.StartAsync());
    }

    public override async Task DisposeAsyncTambahan() => await _broker.DisposeAsync();

    protected override void TambahTetapan(IWebHostBuilder builder)
    {
        builder.UseSetting("Mqtt:Hos", HosBroker);
        builder.UseSetting("Mqtt:Port", PortBroker.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Mqtt:IdKlien", "pmhs-api-ujian");
    }
}

public sealed class PelangganMqttTests(ApiFactoryMqtt factory) : IClassFixture<ApiFactoryMqtt>
{
    [Fact]
    public async Task Kedudukan_diterbitkan_ke_broker_disimpan_dan_dinilai()
    {
        var admin = factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk("MQTT-1", "Syarikat MQTT", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk("MQT1234", "MQTT-1", "BAS_EKSPRES", 80))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/pentadbiran/penyedia", new PenyediaMasuk("broker-ujian", "Penyedia Broker", null, null, null, null))).StatusCode);

        var pelanggan = factory.Services.GetRequiredService<PelangganMqtt>();
        for (var i = 0; i < 100 && !pelanggan.Melanggan; i++) await Task.Delay(100);
        Assert.True(pelanggan.Melanggan);

        var kilang = new MqttClientFactory();
        using var penerbit = kilang.CreateMqttClient();
        await penerbit.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(factory.HosBroker, factory.PortBroker).WithClientId("penyedia-ujian").Build());
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);
        var muatan = JsonSerializer.Serialize(new[]
        {
            new { masa = t0, latitud = 3.1, longitud = 101.6, kelajuanKmj = 95 },
            new { masa = t0.AddSeconds(15), latitud = 3.101, longitud = 101.6, kelajuanKmj = 97 },
        }, JsonSerializerOptions.Web);
        await penerbit.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic("pmhs/telematik/broker-ujian/MQT1234").WithPayload(muatan)
            .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce).Build());

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var bil = 0;
        for (var i = 0; i < 100 && bil < 2; i++)
        {
            await Task.Delay(100);
            bil = await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM telematik.kedudukan WHERE sumber = 'broker-ujian'");
        }
        Assert.Equal(2, bil);
        Assert.Equal("LAJU_BERLEBIHAN", await conn.ExecuteScalarAsync<string>(
            "SELECT jenis FROM telematik.amaran WHERE no_pendaftaran = 'MQT1234'"));
    }
}
