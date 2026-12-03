using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Tiger.Dashboard.Web;
using Xunit;
using static Tiger.Tests.WebShellTests;

namespace Tiger.Tests;

/// <summary>
/// The CP05 Status page (OPS-1) and its polling endpoint, hosted in memory through the same
/// <see cref="ServeHost.Build"/> pipeline as <c>dashboard</c> with a deterministic service log.
/// </summary>
public class StatusPageTests : IDisposable
{
    private readonly string _dataDir;
    private readonly TigerContext _context;
    private readonly ManualTimeProvider _time = new();
    private readonly ServiceLog _log;
    private int _starts;
    private int _stops;

    public StatusPageTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"tiger-status-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_dataDir);
        _context = new TigerContext(_dataDir, TigerEnvironment.CreateCredential(), helixToken: null, new TigerConfig { Sources = [] });
        _log = new ServiceLog(_time, "log-1");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dataDir, recursive: true);
    }

    private TigerRuntime CreateRuntime() => new(
        _context,
        lifecycle => lifecycle with
        {
            Start = () => Interlocked.Increment(ref _starts),
            StopAsync = () =>
            {
                Interlocked.Increment(ref _stops);
                return Task.CompletedTask;
            },
        },
        serviceLog: _log);

    private async Task<WebApplication> StartAsync()
    {
        var app = ServeHost.Build(ServeHost.DefaultPort, _ => CreateRuntime(), web => web.UseTestServer());
        await app.StartAsync();
        return app;
    }

    private void LogSampleEntries()
    {
        _log.Info("Poller", "Polling 2 sources");
        _time.Advance(TimeSpan.FromSeconds(1));
        _log.Success("Ingestion", "Ingested build 42");
        _time.Advance(TimeSpan.FromSeconds(1));
        _log.Warning("Analysis", "Fetched <script>alert('x')</script> & \"quoted\"");
        _time.Advance(TimeSpan.FromSeconds(1));
        _log.Error("Health", "Report failed");
    }

    private static async Task<string> GetAsync(WebApplication app, string path) =>
        await DescribeAsync(await CreateClient(app).GetAsync(path));

    [Fact]
    public async Task StatusPage_RendersBoundedHistoryWithEncodedText()
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /><script src="/status.js" defer></script></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                    <h1>Status</h1>
                    <p>Service log of this <code>dashboard</code> process. History is kept in memory only: the last 500 entries, cleared when the process exits.</p>
                    <form class="log-filter" method="get" action="/status" role="search" aria-label="Filter log entries"><details class="levels"><summary>Levels: <span id="log-levels-summary">All</span></summary>
                            <div class="levels-menu"><label class="level-info"><input type="checkbox" name="level" value="info" checked /> <span class="log-level">Info</span> <span class="level-count" data-level="info">1</span></label><label class="level-success"><input type="checkbox" name="level" value="success" checked /> <span class="log-level">Success</span> <span class="level-count" data-level="success">1</span></label><label class="level-warning"><input type="checkbox" name="level" value="warning" checked /> <span class="log-level">Warning</span> <span class="level-count" data-level="warning">1</span></label><label class="level-error"><input type="checkbox" name="level" value="error" checked /> <span class="log-level">Error</span> <span class="level-count" data-level="error">1</span></label><p class="levels-presets"><a href="/status" data-preset="all">All levels</a> <a href="/status?level=warning&amp;level=error" data-preset="problems">Warnings and errors</a></p></div></details>
                        <input type="search" id="log-search" name="q" value="" placeholder="Filter by service or message" aria-label="Filter by service or message" />
                        <button type="submit" id="log-apply">Apply</button></form>
                    <noscript><p>Reload this page to see new entries.</p></noscript>
                    <p id="log-live" class="log-live" hidden>Checking for new entries every 5 seconds.</p>
                    <section class="state state-disconnected" id="log-disconnected" hidden><h2>Disconnected - retrying</h2>
                <p>Tiger serve did not respond. Retrying every 5 seconds; the log continues from the last entry shown.</p></section>
                    <p id="log-notice" class="log-notice" hidden></p>
                    <p id="log-paused" class="log-paused" hidden>Paused: scrolled back, so new entries do not move the view. <button type="button" id="log-latest">Jump to latest</button></p>
                    <ol id="log" class="log" tabindex="0" aria-label="Service log entries" data-log-id="log-1" data-after="4" data-capacity="500"><li class="log-entry level-info" data-seq="1"><time datetime="2026-11-19T21:17:10.000Z">13:17:10</time> <span class="log-level">Info</span> <span class="log-service">Poller</span> <span class="log-message">Polling 2 sources</span></li><li class="log-entry level-success" data-seq="2"><time datetime="2026-11-19T21:17:11.000Z">13:17:11</time> <span class="log-level">Success</span> <span class="log-service">Ingestion</span> <span class="log-message">Ingested build 42</span></li><li class="log-entry level-warning" data-seq="3"><time datetime="2026-11-19T21:17:12.000Z">13:17:12</time> <span class="log-level">Warning</span> <span class="log-service">Analysis</span> <span class="log-message">Fetched &lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt; &amp; &quot;quoted&quot;</span></li><li class="log-entry level-error" data-seq="4"><time datetime="2026-11-19T21:17:13.000Z">13:17:13</time> <span class="log-level">Error</span> <span class="log-service">Health</span> <span class="log-message">Report failed</span></li></ol>
                    <p id="log-empty" class="log-empty" hidden data-none="No log entries yet." data-filtered="No entries match the current filter.">No entries match the current filter.</p></main></body></html>
            """), await GetAsync(app, "/status"));
    }

    [Theory]
    [InlineData("/status?level=warning&level=error")]
    [InlineData("/status?filter=problems")]
    public async Task StatusPage_WarningAndErrorLevels_HideOtherLevelsWithClasses(string path)
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /><script src="/status.js" defer></script></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                    <h1>Status</h1>
                    <p>Service log of this <code>dashboard</code> process. History is kept in memory only: the last 500 entries, cleared when the process exits.</p>
                    <form class="log-filter" method="get" action="/status" role="search" aria-label="Filter log entries"><details class="levels"><summary>Levels: <span id="log-levels-summary">Warning, Error</span></summary>
                            <div class="levels-menu"><label class="level-info"><input type="checkbox" name="level" value="info" /> <span class="log-level">Info</span> <span class="level-count" data-level="info">1</span></label><label class="level-success"><input type="checkbox" name="level" value="success" /> <span class="log-level">Success</span> <span class="level-count" data-level="success">1</span></label><label class="level-warning"><input type="checkbox" name="level" value="warning" checked /> <span class="log-level">Warning</span> <span class="level-count" data-level="warning">1</span></label><label class="level-error"><input type="checkbox" name="level" value="error" checked /> <span class="log-level">Error</span> <span class="level-count" data-level="error">1</span></label><p class="levels-presets"><a href="/status" data-preset="all">All levels</a> <a href="/status?level=warning&amp;level=error" data-preset="problems">Warnings and errors</a></p></div></details>
                        <input type="search" id="log-search" name="q" value="" placeholder="Filter by service or message" aria-label="Filter by service or message" />
                        <button type="submit" id="log-apply">Apply</button></form>
                    <noscript><p>Reload this page to see new entries.</p></noscript>
                    <p id="log-live" class="log-live" hidden>Checking for new entries every 5 seconds.</p>
                    <section class="state state-disconnected" id="log-disconnected" hidden><h2>Disconnected - retrying</h2>
                <p>Tiger serve did not respond. Retrying every 5 seconds; the log continues from the last entry shown.</p></section>
                    <p id="log-notice" class="log-notice" hidden></p>
                    <p id="log-paused" class="log-paused" hidden>Paused: scrolled back, so new entries do not move the view. <button type="button" id="log-latest">Jump to latest</button></p>
                    <ol id="log" class="log hide-info hide-success" tabindex="0" aria-label="Service log entries" data-log-id="log-1" data-after="4" data-capacity="500"><li class="log-entry level-info" data-seq="1"><time datetime="2026-11-19T21:17:10.000Z">13:17:10</time> <span class="log-level">Info</span> <span class="log-service">Poller</span> <span class="log-message">Polling 2 sources</span></li><li class="log-entry level-success" data-seq="2"><time datetime="2026-11-19T21:17:11.000Z">13:17:11</time> <span class="log-level">Success</span> <span class="log-service">Ingestion</span> <span class="log-message">Ingested build 42</span></li><li class="log-entry level-warning" data-seq="3"><time datetime="2026-11-19T21:17:12.000Z">13:17:12</time> <span class="log-level">Warning</span> <span class="log-service">Analysis</span> <span class="log-message">Fetched &lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt; &amp; &quot;quoted&quot;</span></li><li class="log-entry level-error" data-seq="4"><time datetime="2026-11-19T21:17:13.000Z">13:17:13</time> <span class="log-level">Error</span> <span class="log-service">Health</span> <span class="log-message">Report failed</span></li></ol>
                    <p id="log-empty" class="log-empty" hidden data-none="No log entries yet." data-filtered="No entries match the current filter.">No entries match the current filter.</p></main></body></html>
            """), await GetAsync(app, path));
    }

    [Fact]
    public async Task StatusPage_LevelsAndSearch_IgnoreUnknownLevelsAndHideSearchMisses()
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /><script src="/status.js" defer></script></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                    <h1>Status</h1>
                    <p>Service log of this <code>dashboard</code> process. History is kept in memory only: the last 500 entries, cleared when the process exits.</p>
                    <form class="log-filter" method="get" action="/status" role="search" aria-label="Filter log entries"><details class="levels"><summary>Levels: <span id="log-levels-summary">Info, Error</span></summary>
                            <div class="levels-menu"><label class="level-info"><input type="checkbox" name="level" value="info" checked /> <span class="log-level">Info</span> <span class="level-count" data-level="info">1</span></label><label class="level-success"><input type="checkbox" name="level" value="success" /> <span class="log-level">Success</span> <span class="level-count" data-level="success">1</span></label><label class="level-warning"><input type="checkbox" name="level" value="warning" /> <span class="log-level">Warning</span> <span class="level-count" data-level="warning">1</span></label><label class="level-error"><input type="checkbox" name="level" value="error" checked /> <span class="log-level">Error</span> <span class="level-count" data-level="error">1</span></label><p class="levels-presets"><a href="/status" data-preset="all">All levels</a> <a href="/status?level=warning&amp;level=error" data-preset="problems">Warnings and errors</a></p></div></details>
                        <input type="search" id="log-search" name="q" value="FAIL" placeholder="Filter by service or message" aria-label="Filter by service or message" />
                        <button type="submit" id="log-apply">Apply</button></form>
                    <noscript><p>Reload this page to see new entries.</p></noscript>
                    <p id="log-live" class="log-live" hidden>Checking for new entries every 5 seconds.</p>
                    <section class="state state-disconnected" id="log-disconnected" hidden><h2>Disconnected - retrying</h2>
                <p>Tiger serve did not respond. Retrying every 5 seconds; the log continues from the last entry shown.</p></section>
                    <p id="log-notice" class="log-notice" hidden></p>
                    <p id="log-paused" class="log-paused" hidden>Paused: scrolled back, so new entries do not move the view. <button type="button" id="log-latest">Jump to latest</button></p>
                    <ol id="log" class="log hide-success hide-warning" tabindex="0" aria-label="Service log entries" data-log-id="log-1" data-after="4" data-capacity="500"><li class="log-entry level-info" data-seq="1" hidden><time datetime="2026-11-19T21:17:10.000Z">13:17:10</time> <span class="log-level">Info</span> <span class="log-service">Poller</span> <span class="log-message">Polling 2 sources</span></li><li class="log-entry level-success" data-seq="2" hidden><time datetime="2026-11-19T21:17:11.000Z">13:17:11</time> <span class="log-level">Success</span> <span class="log-service">Ingestion</span> <span class="log-message">Ingested build 42</span></li><li class="log-entry level-warning" data-seq="3" hidden><time datetime="2026-11-19T21:17:12.000Z">13:17:12</time> <span class="log-level">Warning</span> <span class="log-service">Analysis</span> <span class="log-message">Fetched &lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt; &amp; &quot;quoted&quot;</span></li><li class="log-entry level-error" data-seq="4"><time datetime="2026-11-19T21:17:13.000Z">13:17:13</time> <span class="log-level">Error</span> <span class="log-service">Health</span> <span class="log-message">Report failed</span></li></ol>
                    <p id="log-empty" class="log-empty" hidden data-none="No log entries yet." data-filtered="No entries match the current filter.">No entries match the current filter.</p></main></body></html>
            """), await GetAsync(app, "/status?level=Info&level=error&level=bogus&q=%20FAIL%20"));
    }

    [Fact]
    public async Task StatusPage_NoKnownLevel_ShowsNoEntries()
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /><script src="/status.js" defer></script></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                    <h1>Status</h1>
                    <p>Service log of this <code>dashboard</code> process. History is kept in memory only: the last 500 entries, cleared when the process exits.</p>
                    <form class="log-filter" method="get" action="/status" role="search" aria-label="Filter log entries"><details class="levels"><summary>Levels: <span id="log-levels-summary">None</span></summary>
                            <div class="levels-menu"><label class="level-info"><input type="checkbox" name="level" value="info" /> <span class="log-level">Info</span> <span class="level-count" data-level="info">1</span></label><label class="level-success"><input type="checkbox" name="level" value="success" /> <span class="log-level">Success</span> <span class="level-count" data-level="success">1</span></label><label class="level-warning"><input type="checkbox" name="level" value="warning" /> <span class="log-level">Warning</span> <span class="level-count" data-level="warning">1</span></label><label class="level-error"><input type="checkbox" name="level" value="error" /> <span class="log-level">Error</span> <span class="level-count" data-level="error">1</span></label><p class="levels-presets"><a href="/status" data-preset="all">All levels</a> <a href="/status?level=warning&amp;level=error" data-preset="problems">Warnings and errors</a></p></div></details>
                        <input type="search" id="log-search" name="q" value="" placeholder="Filter by service or message" aria-label="Filter by service or message" />
                        <button type="submit" id="log-apply">Apply</button></form>
                    <noscript><p>Reload this page to see new entries.</p></noscript>
                    <p id="log-live" class="log-live" hidden>Checking for new entries every 5 seconds.</p>
                    <section class="state state-disconnected" id="log-disconnected" hidden><h2>Disconnected - retrying</h2>
                <p>Tiger serve did not respond. Retrying every 5 seconds; the log continues from the last entry shown.</p></section>
                    <p id="log-notice" class="log-notice" hidden></p>
                    <p id="log-paused" class="log-paused" hidden>Paused: scrolled back, so new entries do not move the view. <button type="button" id="log-latest">Jump to latest</button></p>
                    <ol id="log" class="log hide-info hide-success hide-warning hide-error" tabindex="0" aria-label="Service log entries" data-log-id="log-1" data-after="4" data-capacity="500"><li class="log-entry level-info" data-seq="1"><time datetime="2026-11-19T21:17:10.000Z">13:17:10</time> <span class="log-level">Info</span> <span class="log-service">Poller</span> <span class="log-message">Polling 2 sources</span></li><li class="log-entry level-success" data-seq="2"><time datetime="2026-11-19T21:17:11.000Z">13:17:11</time> <span class="log-level">Success</span> <span class="log-service">Ingestion</span> <span class="log-message">Ingested build 42</span></li><li class="log-entry level-warning" data-seq="3"><time datetime="2026-11-19T21:17:12.000Z">13:17:12</time> <span class="log-level">Warning</span> <span class="log-service">Analysis</span> <span class="log-message">Fetched &lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt; &amp; &quot;quoted&quot;</span></li><li class="log-entry level-error" data-seq="4"><time datetime="2026-11-19T21:17:13.000Z">13:17:13</time> <span class="log-level">Error</span> <span class="log-service">Health</span> <span class="log-message">Report failed</span></li></ol>
                    <p id="log-empty" class="log-empty" data-none="No log entries yet." data-filtered="No entries match the current filter.">No entries match the current filter.</p></main></body></html>
            """), await GetAsync(app, "/status?level=none"));
    }

    [Fact]
    public async Task StatusPage_EmptyLog_ShowsEmptyState()
    {
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Status - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /><script src="/status.js" defer></script></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                    <h1>Status</h1>
                    <p>Service log of this <code>dashboard</code> process. History is kept in memory only: the last 500 entries, cleared when the process exits.</p>
                    <form class="log-filter" method="get" action="/status" role="search" aria-label="Filter log entries"><details class="levels"><summary>Levels: <span id="log-levels-summary">Warning, Error</span></summary>
                            <div class="levels-menu"><label class="level-info"><input type="checkbox" name="level" value="info" /> <span class="log-level">Info</span> <span class="level-count" data-level="info">0</span></label><label class="level-success"><input type="checkbox" name="level" value="success" /> <span class="log-level">Success</span> <span class="level-count" data-level="success">0</span></label><label class="level-warning"><input type="checkbox" name="level" value="warning" checked /> <span class="log-level">Warning</span> <span class="level-count" data-level="warning">0</span></label><label class="level-error"><input type="checkbox" name="level" value="error" checked /> <span class="log-level">Error</span> <span class="level-count" data-level="error">0</span></label><p class="levels-presets"><a href="/status" data-preset="all">All levels</a> <a href="/status?level=warning&amp;level=error" data-preset="problems">Warnings and errors</a></p></div></details>
                        <input type="search" id="log-search" name="q" value="" placeholder="Filter by service or message" aria-label="Filter by service or message" />
                        <button type="submit" id="log-apply">Apply</button></form>
                    <noscript><p>Reload this page to see new entries.</p></noscript>
                    <p id="log-live" class="log-live" hidden>Checking for new entries every 5 seconds.</p>
                    <section class="state state-disconnected" id="log-disconnected" hidden><h2>Disconnected - retrying</h2>
                <p>Tiger serve did not respond. Retrying every 5 seconds; the log continues from the last entry shown.</p></section>
                    <p id="log-notice" class="log-notice" hidden></p>
                    <p id="log-paused" class="log-paused" hidden>Paused: scrolled back, so new entries do not move the view. <button type="button" id="log-latest">Jump to latest</button></p>
                    <ol id="log" class="log hide-info hide-success" tabindex="0" aria-label="Service log entries" data-log-id="log-1" data-after="0" data-capacity="500"></ol>
                    <p id="log-empty" class="log-empty" data-none="No log entries yet." data-filtered="No entries match the current filter.">No log entries yet.</p></main></body></html>
            """), await GetAsync(app, "/status?level=warning&level=error"));
    }

    [Fact]
    public async Task Entries_ReturnsOnlyEntriesAfterSequence()
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            200 application/json; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            {"logId":"log-1","oldest":1,"latest":4,"capacity":500,"entries":[{"sequence":1,"timestamp":"2026-11-19T21:17:10.000Z","time":"13:17:10","level":"info","service":"Poller","message":"Polling 2 sources"},{"sequence":2,"timestamp":"2026-11-19T21:17:11.000Z","time":"13:17:11","level":"success","service":"Ingestion","message":"Ingested build 42"},{"sequence":3,"timestamp":"2026-11-19T21:17:12.000Z","time":"13:17:12","level":"warning","service":"Analysis","message":"Fetched \u003Cscript\u003Ealert(\u0027x\u0027)\u003C/script\u003E \u0026 \u0022quoted\u0022"},{"sequence":4,"timestamp":"2026-11-19T21:17:13.000Z","time":"13:17:13","level":"error","service":"Health","message":"Report failed"}]}
            """), await GetAsync(app, "/status/entries?after=0"));
        Assert.Equal(Expected("""
            200 application/json; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            {"logId":"log-1","oldest":1,"latest":4,"capacity":500,"entries":[{"sequence":3,"timestamp":"2026-11-19T21:17:12.000Z","time":"13:17:12","level":"warning","service":"Analysis","message":"Fetched \u003Cscript\u003Ealert(\u0027x\u0027)\u003C/script\u003E \u0026 \u0022quoted\u0022"},{"sequence":4,"timestamp":"2026-11-19T21:17:13.000Z","time":"13:17:13","level":"error","service":"Health","message":"Report failed"}]}
            """), await GetAsync(app, "/status/entries?after=2"));
        Assert.Equal(Expected("""
            200 application/json; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            {"logId":"log-1","oldest":1,"latest":4,"capacity":500,"entries":[]}
            """), await GetAsync(app, "/status/entries?after=4"));
    }

    [Fact]
    public async Task Entries_MissingAfter_ReturnsWholeHistory()
    {
        LogSampleEntries();
        await using var app = await StartAsync();

        Assert.Equal(await GetAsync(app, "/status/entries?after=0"), await GetAsync(app, "/status/entries"));
    }

    [Fact]
    public async Task Entries_AfterEvictedSequence_ReturnsRetainedHistoryWithOldest()
    {
        for (var i = 1; i <= ServiceLog.MaxEntries + 2; i++)
        {
            _log.Info("Poller", $"m{i}");
        }

        await using var app = await StartAsync();

        var response = await CreateClient(app).GetAsync("/status/entries?after=1");
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var entries = root.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(
            "200 application/json; charset=utf-8 logId=log-1 oldest=3 latest=502 capacity=500 count=500",
            $"{(int)response.StatusCode} {response.Content.Headers.ContentType} logId={root.GetProperty("logId")} oldest={root.GetProperty("oldest")} latest={root.GetProperty("latest")} capacity={root.GetProperty("capacity")} count={entries.Count}");
        Assert.Equal(Enumerable.Range(3, 500).Select(i => (long)i), entries.Select(e => e.GetProperty("sequence").GetInt64()));
    }

    [Theory]
    [InlineData("/status/entries?after=abc")]
    [InlineData("/status/entries?after=-1")]
    [InlineData("/status/entries?after=")]
    [InlineData("/status/entries?after=1&after=2")]
    [InlineData("/status/entries?after=99999999999999999999")]
    public async Task Entries_InvalidAfter_IsBadRequest(string path)
    {
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            400 text/plain; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            invalid after: expected a non-negative integer sequence number

            """), await GetAsync(app, path));
    }

    [Fact]
    public async Task UnknownStatusDeepLink_IsNotFound()
    {
        await using var app = await StartAsync();

        Assert.Equal(Expected("""
            404 text/html; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Not found - Tiger</title>
                <link rel="stylesheet" href="/tiger.css" /></head>
            <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                    <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status">Status</a></li></ul></nav></header>
                <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Not found</li></ol></nav>
                    <h1>Not found</h1>
                    <section class="state state-not-found"><h2>Page not found</h2>
                <p>There is no page at <code>/status/unknown</code>.</p>
                    <p><a href="/">Go to the command center</a></p></section></main></body></html>
            """), await GetAsync(app, "/status/unknown"));
        Assert.Equal("404", $"{(int)(await CreateClient(app).GetAsync("/status/entries/x")).StatusCode}");
    }

    [Fact]
    public async Task Script_IsServedFromEmbeddedResource()
    {
        await using var app = await StartAsync();
        using var resource = typeof(ServeHost).Assembly.GetManifestResourceStream("Tiger.Dashboard.Web.status.js")!;
        using var reader = new StreamReader(resource);

        Assert.Equal(Expected($"""
            200 text/javascript; charset=utf-8
            Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
            X-Content-Type-Options: nosniff
            Referrer-Policy: same-origin

            {reader.ReadToEnd()}
            """), await GetAsync(app, "/status.js"));
    }

    [Fact]
    public async Task StatusRoutes_KeepHostProtection()
    {
        await using var app = await StartAsync();

        var response = await CreateClient(app, "evil.example:5199").GetAsync("/status/entries?after=0");

        Assert.Equal("400 invalid host\n", $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Polling_DoesNotStartOrStopServices()
    {
        await using var app = await StartAsync();
        var client = CreateClient(app);

        for (var i = 0; i < 5; i++)
        {
            await client.GetAsync("/status");
            await client.GetAsync("/status/entries?after=0");
        }

        Assert.Equal("starts=7 stops=0", $"starts={_starts} stops={_stops}");
    }

    [Fact]
    public async Task RuntimeNotCreatedYet_PageAndEntriesAreExplicitlyNotReady()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var app = ServeHost.Build(
            ServeHost.DefaultPort,
            _ =>
            {
                entered.Set();
                release.Wait();
                return CreateRuntime();
            },
            web => web.UseTestServer());
        var start = Task.Run(() => app.StartAsync());
        try
        {
            entered.Wait();
            Assert.Equal(Expected("""
                503 text/html; charset=utf-8
                Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
                X-Content-Type-Options: nosniff
                Referrer-Policy: same-origin

                <!DOCTYPE html>
                <html lang="en"><head><meta charset="utf-8">
                    <meta name="viewport" content="width=device-width, initial-scale=1">
                    <title>Status - Tiger</title>
                    <link rel="stylesheet" href="/tiger.css" /></head>
                <body><header class="shell-header"><a class="brand" href="/">TIGER</a>
                        <nav class="areas" aria-label="Areas"><ul><li><a href="/builds">Builds</a></li><li><a href="/tests">Tests</a></li><li><a href="/health">Health</a></li><li><a href="/analysis">Analysis</a></li><li><a href="/agents">Agents</a></li><li><a href="/config">Configuration</a></li><li><a href="/status" aria-current="page">Status</a></li></ul></nav></header>
                    <main><nav class="breadcrumbs" aria-label="Breadcrumb"><ol><li><a href="/">Tiger</a></li><li aria-current="page">Status</li></ol></nav>
                        <h1>Status</h1>
                        <section class="state state-not-ready"><h2>Service log not available yet</h2>
                    <p>Tiger is still starting its background services. Reload this page in a moment.</p></section></main></body></html>
                """), await GetAsync(app, "/status"));
            Assert.Equal(Expected("""
                503 text/plain; charset=utf-8
                Content-Security-Policy: default-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
                X-Content-Type-Options: nosniff
                Referrer-Policy: same-origin

                service log not available yet

                """), await GetAsync(app, "/status/entries?after=0"));
        }
        finally
        {
            release.Set();
            await start;
            await app.DisposeAsync();
        }
    }
}
