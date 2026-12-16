using N_m3u8DL_RE.CommandLine;
using N_m3u8DL_RE.Common.Log;
using N_m3u8DL_RE.Common.Resource;
using N_m3u8DL_RE.Job;
using N_m3u8DL_RE.Util;
using System.Net;

namespace N_m3u8DL_RE;

internal class Program
{
    static async Task Main(string[] args)
    {
        // 处理NT6.0及以下System.CommandLine报错CultureNotFound问题
        if (OperatingSystem.IsWindows()) 
        {
            var osVersion = Environment.OSVersion.Version;
            if (osVersion.Major < 6 || osVersion is { Major: 6, Minor: 0 })
            {
                Environment.SetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1");
            }
        }
        
        Console.CancelKeyPress += (_, _) => RestoreTerminal();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreTerminal();
        ServicePointManager.DefaultConnectionLimit = 1024;
        try { Console.CursorVisible = true; } catch { }

        string loc = CultureUtil.GetCurrentCultureName();

        // 处理用户-h等请求
        var index = -1;
        var list = new List<string>(args);
        if ((index = list.IndexOf("--ui-language")) != -1 && list.Count > index + 1 && new List<string> { "en-US", "zh-CN", "zh-TW" }.Contains(list[index + 1]))
        {
            loc = list[index + 1];
        }
        
        ResString.CurrentLoc = loc;

        CultureUtil.ChangeCurrentCultureName(loc);

        await CommandInvoker.InvokeArgs(args, DoWorkAsync);
    }

    static void RestoreTerminal()
    {
        try
        {
            Logger.Extra("Program Exit...");
            Console.CursorVisible = true;
            if (!OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start("tput", "cnorm");
            }
        }
        catch { }
    }

    static async Task DoWorkAsync(MyOption option)
    {
        var job = new DownloadJob(option)
        {
            UpdateCheck = CheckUpdateAsync,
        };

        var probe = await job.ProbeAsync();
        var selectedStreams = job.SelectStreams(probe);

        var outcome = await job.DownloadAsync(selectedStreams);
        if (outcome == JobOutcome.Succeeded)
        {
            Logger.InfoMarkUp("[white on green]Done[/]");
        }
        else if (outcome == JobOutcome.Failed)
        {
            Logger.ErrorMarkUp("[white on red]Failed[/]");
            Environment.ExitCode = 1;
        }
    }

    static async Task CheckUpdateAsync()
    {
        try
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version!;
            string nowVer = $"v{ver.Major}.{ver.Minor}.{ver.Build}";
            string redirctUrl = await Get302Async("https://github.com/nilaoda/N_m3u8DL-RE/releases/latest");
            string latestVer = redirctUrl.Replace("https://github.com/nilaoda/N_m3u8DL-RE/releases/tag/", "");
            if (!latestVer.StartsWith(nowVer) && !latestVer.StartsWith("https"))
            {
                Console.Title = $"{ResString.newVersionFound} {latestVer}";
                Logger.InfoMarkUp($"[cyan]{ResString.newVersionFound}[/] [red]{latestVer}[/]");
            }
        }
        catch (Exception)
        {
            ;
        }
    }

    // 重定向
    static async Task<string> Get302Async(string url)
    {
        // this allows you to set the settings so that we can get the redirect url
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false
        };
        var redirectedUrl = "";
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(url);
        using var content = response.Content;
        // ... Read the response to see if we have the redirected url
        if (response.StatusCode != HttpStatusCode.Found) return redirectedUrl;
        
        var headers = response.Headers;
        if (headers.Location != null)
        {
            redirectedUrl = headers.Location.AbsoluteUri;
        }

        return redirectedUrl;
    }
}
