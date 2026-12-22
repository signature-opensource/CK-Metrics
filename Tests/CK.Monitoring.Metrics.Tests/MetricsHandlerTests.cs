using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CK.AppIdentity.Monitoring.Metrics;
using CK.Core;
using CK.Metrics;
using CK.Monitoring.Handlers;
using FASTER.core;
using NUnit.Framework;
using Shouldly;
using static CK.Testing.MonitorTestHelper;

namespace CK.Monitoring.Metrics.Tests;

[TestFixture]
public class MetricsHandlerTests
{
    [Test, CancelAfter( 10000 )]
    public async Task MetricsLogHandler_writes_metrics_to_FasterLog_Async( CancellationToken ct )
    {
        var fasterLogPath = PrepareFasterLogDir();

        // Create FasterLog.
        using var device = Devices.CreateLogDevice( Path.Combine( fasterLogPath, "metrics.log" ), preallocateFile: false );
        var logSettings = new FasterLogSettings { LogDevice = device };
        using var log = new FasterLog( logSettings );

        // Create handler configuration.
        var handlerConfig = new MetricsLogHandlerConfiguration { CommitRate = 1 };

        await using var go = GrandOutput.EnsureActiveDefault( new GrandOutputConfiguration
        {
            MinimalFilter = LogFilter.Debug,
            Handlers =
            {
                handlerConfig,
                new TextFileConfiguration() { Path = "Text" }
            }
        } );

        // Inject FasterLog into handler via action.
        var setAction = new SetMetricsFasterLogAction( log );
        go.Sink.Submit( setAction );
        await setAction.Completion;
        setAction.HandlerFound.ShouldBeTrue();

        DotNetMetrics.ApplyConfiguration( new MetricsConfiguration
        {
            AutoObservableTimer = 50,
            Configurations =
            {
                (new InstrumentMatcher( "*" ), InstrumentConfiguration.BasicEnabled)
            }
        }, waitForApplication: true );

        // Create meters and record measurements.
        const int meterCount = 5;
        const int measureCount = 10;

        for( int i = 0; i < meterCount; i++ )
        {
            using var m = new Meter( $"test.meter{i}", "1.0" );
            var gauge = m.CreateGauge<int>( $"test.instrument{i}" );
            for( int j = 0; j < measureCount; j++ )
            {
                gauge.Record( j, new KeyValuePair<string, object?>( "a", "b" + j ) );
            }
        }

        // Wait for the entries to be written to FasterLog: the metrics flow through the observable timer and the sink of
        // the GrandOutput, a fixed delay is not enough on a loaded machine (a parallel build): read until every measure
        // and every disposed meter is there, or a timeout.
        var monitor = new ActivityMonitor( "TestMetricsLogDispatcher" );
        List<(DateTime Time, string Text)> entries;
        TestMetricsLogDispatcher dispatcher;
        var limit = DateTime.UtcNow.AddSeconds( 30 );
        do
        {
            await Task.Delay( 100, ct );
            await log.CommitAsync( ct );
            entries = ReadEntries( log );
            // Parse entries using dispatcher.
            dispatcher = new TestMetricsLogDispatcher();
            foreach( var entry in entries )
            {
                dispatcher.Add( monitor, entry.Time, entry.Text );
            }
        }
        while( (dispatcher.Measures.Count < meterCount * measureCount || dispatcher.DisposedMeters.Count < meterCount)
               && DateTime.UtcNow < limit );

        // Verify entries were written.
        entries.Count.ShouldBeGreaterThan( 0 );

        // Verify dispatched entries.
        dispatcher.NewMeters.Count.ShouldBe( meterCount );
        dispatcher.Instruments.Count.ShouldBe( meterCount );
        dispatcher.Measures.Count.ShouldBe( meterCount * measureCount );
        dispatcher.DisposedMeters.Count.ShouldBe( meterCount );
    }

    static List<(DateTime Time, string Text)> ReadEntries( FasterLog log )
    {
        var entries = new List<(DateTime Time, string Text)>();
        using var iter = log.Scan( 0, long.MaxValue );
        while( iter.GetNext( out var data, out var length, out _ ) )
        {
            var dateTime = DateTime.FromBinary( BitConverter.ToInt64( data, 0 ) );
            var text = Encoding.ASCII.GetString( data, sizeof( long ), length - sizeof( long ) );
            entries.Add( (dateTime, text) );
        }
        return entries;
    }

    [Test]
    public void SetFasterLog_throws_if_already_set()
    {
        var fasterLogPath = PrepareFasterLogDir();

        using var device = Devices.CreateLogDevice( Path.Combine( fasterLogPath, "metrics.log" ), preallocateFile: false );
        var logSettings = new FasterLogSettings { LogDevice = device };
        using var log = new FasterLog( logSettings );

        var handler = new MetricsLogHandler( new MetricsLogHandlerConfiguration() );
        handler.SetFasterLog( log );

        Should.Throw<InvalidOperationException>( () => handler.SetFasterLog( log ) )
              .Message.ShouldStartWith( "FasterLog is already set." );
    }

    [Test]
    public async Task ApplyConfigurationAsync_accepts_same_handler_type_Async()
    {
        var handler = new MetricsLogHandler( new MetricsLogHandlerConfiguration { CommitRate = 1 } );
        await handler.ActivateAsync( TestHelper.Monitor );

        var newConfig = new MetricsLogHandlerConfiguration { CommitRate = 5 };
        var result = await handler.ApplyConfigurationAsync( TestHelper.Monitor, newConfig );

        result.ShouldBeTrue();
    }

    [Test]
    public async Task ApplyConfigurationAsync_rejects_different_handler_type_Async()
    {
        var handler = new MetricsLogHandler( new MetricsLogHandlerConfiguration() );
        await handler.ActivateAsync( TestHelper.Monitor );

        var otherConfig = new TextFileConfiguration { Path = "test" };
        var result = await handler.ApplyConfigurationAsync( TestHelper.Monitor, otherConfig );

        result.ShouldBeFalse();
    }

    string PrepareFasterLogDir()
    {
        var path = Path.Combine( TestHelper.TestProjectFolder, "Logs", TestContext.CurrentContext.Test.Name,
            "FasterLog" );
        if( Directory.Exists( path ) ) Directory.Delete( path, true );
        Directory.CreateDirectory( path );
        return path;
    }

    record struct MeasureInfo( FullInstrumentInfo instrument, DateTime measureTime, ParsedMeasureLog measure );

    class TestMetricsLogDispatcher : MetricsLogDispatcher
    {
        public List<MeterInfo> NewMeters { get; } = new List<MeterInfo>();
        public List<MeterInfo> DisposedMeters { get; } = new List<MeterInfo>();
        public List<FullInstrumentInfo> Instruments { get; } = new List<FullInstrumentInfo>();
        public List<MeasureInfo> Measures { get; } = new List<MeasureInfo>();

        protected override object? OnNewMeter( IActivityMonitor monitor, MeterInfo info )
        {
            NewMeters.Add( info );
            return this;
        }

        protected override void OnDisposedMeter( IActivityMonitor monitor, MeterInfo meter, object? meterState,
            IReadOnlyList<(FullInstrumentInfo? Instrument, object? InstrumentState)> instruments )
        {
            DisposedMeters.Add( meter );
        }

        protected override object? OnNewInstrument( IActivityMonitor monitor, FullInstrumentInfo instrument,
            object? meterState )
        {
            Instruments.Add( instrument );
            return this;
        }

        protected override void OnMeasure( IActivityMonitor monitor, FullInstrumentInfo instrument,
            object? instrumentState, DateTime measureTime,
            in ParsedMeasureLog measure )
        {
            Measures.Add( new MeasureInfo( instrument, measureTime, measure ) );
        }
    }
}
