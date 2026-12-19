using System.Collections.Concurrent;
using URHomeProxy.Data;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed class HuntEngine
{
    private readonly IURNetworkClient _urClient;
    private readonly IResidentialAnalyzer _analyzer;
    private readonly ProviderCache _cache;

    private readonly object _stateLock = new();
    private CancellationTokenSource? _huntCts;
    private Task? _huntTask;
    private long _seq;
    private readonly Queue<HuntEventMessage> _recentEvents = new();
    private readonly ConcurrentDictionary<Guid, Action<HuntEventMessage>> _subscribers = new();

    private string? _lastCreatedUnconfirmedClientId;
    private DateTimeOffset _lastCreateTime = DateTimeOffset.MinValue;

    public bool IsRunning { get; private set; }
    public HuntRequest? CurrentRequest { get; private set; }
    public LockedResidentialResult? LockedResult { get; private set; }
    public HuntStats Stats { get; private set; } = FreshStats();
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }

    public Func<LockedResidentialResult, HuntRequest, Task>? OnLockedAsync { get; set; }

    public HuntEngine(IURNetworkClient urClient, IResidentialAnalyzer analyzer, ProviderCache cache)
    {
        _urClient = urClient;
        _analyzer = analyzer;
        _cache = cache;
    }

    private static HuntStats FreshStats() => new(0, 0, 0, 0, new Dictionary<string, int>
    {
        ["dead"] = 0,
        ["datacenter"] = 0,
        ["country_mismatch"] = 0,
        ["isp_mismatch"] = 0,
        ["unstable"] = 0,
        ["high_risk"] = 0,
        ["blacklist"] = 0,
        ["detector_failed"] = 0,
    });

    public Guid Subscribe(Action<HuntEventMessage> handler)
    {
        var id = Guid.NewGuid();
        _subscribers[id] = handler;
        return id;
    }

    public void Unsubscribe(Guid id) => _subscribers.TryRemove(id, out _);

    public List<HuntEventMessage> GetRecentEvents()
    {
        lock (_stateLock) return _recentEvents.ToList();
    }

    public void ClearEvents()
    {
        lock (_stateLock) _recentEvents.Clear();
    }

    public void SetLockedResult(LockedResidentialResult? result)
    {
        lock (_stateLock) LockedResult = result;
    }

    public void Emit(string type, string level, string message, object? data = null)
    {
        HuntEventMessage ev;
        lock (_stateLock)
        {
            _seq++;
            ev = new HuntEventMessage(_seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), type, level, message, data);
            _recentEvents.Enqueue(ev);
            while (_recentEvents.Count > 250) _recentEvents.Dequeue();
        }
        foreach (var sub in _subscribers.Values)
        {
            try { sub(ev); } catch { }
        }
    }

    public async Task<(ProxyEndpoint Proxy, DetectorEvaluationResult Eval)?> InspectActiveProxyAsync(
        string token,
        HuntRequest? criteria = null,
        CancellationToken ct = default)
    {
        var (proxies, _) = await _urClient.ListProxiesAsync(token, ct);
        var active = proxies.FirstOrDefault();
        if (active is null) return null;

        var req = criteria ?? new HuntRequest { CountryCode = "", RequireResidential = true };
        Emit("inspect_started", "info", $"开始无损检测当前代理 {active.ProxyHost}:{active.HttpProxyPort}…");
        var eval = await _analyzer.AnalyzeAsync(active, req, runAllDiagnostics: true, onStage: stage =>
        {
            Emit("stage", stage.Status == "pass" ? "ok" : stage.Status == "fail" ? "warn" : "info",
                $"[{stage.Stage}] {stage.Summary}", stage);
            return Task.CompletedTask;
        }, ct: ct);

        if (eval.Passed && eval.ExitIp is not null)
        {
            var cc = eval.CountryCode ?? req.CountryCode;
            var locked = new LockedResidentialResult(
                Guid.NewGuid().ToString("N")[..12],
                DateTimeOffset.UtcNow,
                eval.ExitIp,
                cc,
                CountryCatalog.GetChineseName(cc, cc),
                eval.Region,
                eval.City,
                eval.Isp,
                eval.Org,
                eval.Asn,
                Math.Round(eval.LatencyMs, 1),
                eval.PurityScore,
                eval.IsResidential,
                eval.IsNative,
                eval.SingleExitProbes,
                eval.Diagnostics,
                eval.Stages,
                active);
            SetLockedResult(locked);
            Emit("inspect_done", "ok", $"当前代理已通过家宽检测：{eval.ExitIp}（{eval.Isp}，纯净度 {eval.PurityScore}）", locked);
        }
        else
        {
            Emit("inspect_done", "warn", $"当前代理未通过家宽标准：{eval.Reason}", eval);
        }

        return (active, eval);
    }

    public Task StartHuntAsync(string token, bool planPro, HuntRequest request)
    {
        lock (_stateLock)
        {
            if (IsRunning) throw new InvalidOperationException("家宽优选任务正在运行中");
            if (string.IsNullOrWhiteSpace(request.CountryLocationId))
                throw new ArgumentException("请先选择目标国家");

            IsRunning = true;
            CurrentRequest = request;
            Stats = FreshStats();
            StartedAt = DateTimeOffset.UtcNow;
            EndedAt = null;
            _huntCts = new CancellationTokenSource();
            var ct = _huntCts.Token;
            _huntTask = Task.Run(() => RunHuntLoopAsync(token, planPro, request, ct));
        }
        return Task.CompletedTask;
    }

    public async Task StopHuntAsync(string? token = null)
    {
        CancellationTokenSource? cts;
        Task? runningTask;
        string? staleId;
        lock (_stateLock)
        {
            cts = _huntCts;
            runningTask = _huntTask;
            staleId = _lastCreatedUnconfirmedClientId;
            _lastCreatedUnconfirmedClientId = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (runningTask is not null)
        {
            try { await runningTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }

        if (!string.IsNullOrEmpty(staleId) && !string.IsNullOrEmpty(token))
        {
            try
            {
                await _urClient.RemoveClientAsync(token, staleId);
                Emit("info", "info", $"已清理未确认的临时代理槽位 {staleId[..Math.Min(8, staleId.Length)]}");
            }
            catch { }
        }

        lock (_stateLock)
        {
            IsRunning = false;
            EndedAt ??= DateTimeOffset.UtcNow;
        }
        Emit("hunt_stopped", "warn", "家宽优选已停止");
    }

    private async Task RunHuntLoopAsync(string token, bool planPro, HuntRequest req, CancellationToken ct)
    {
        _cache.ResetBatchTracker();
        var countryLabel = $"{req.CountryName} ({req.CountryCode})";
        var modeLabel = req.Mode == "fixed" ? "固定节点锁定" : "单出口国家抽卡";
        Emit("hunt_started", "info",
            $"开始优选 {countryLabel} 家宽 · 模式={modeLabel} · 最多尝试 {req.MaxAttempts} 次",
            new { request = req });

        try
        {
            // Step 1: Inspect slots on URnetwork account
            var (existingProxies, detectedPro) = await _urClient.ListProxiesAsync(token, ct);
            planPro = planPro || detectedPro;
            var slotLimit = planPro ? 20 : 1;

            if (existingProxies.Count >= slotLimit)
            {
                if (!planPro && existingProxies.Count == 1 && req.ReplaceExistingProxy)
                {
                    var old = existingProxies[0];
                    Emit("info", "warn", $"免费账号仅 1 个代理槽位，正在自动释放旧代理 {old.ClientId[..Math.Min(8, old.ClientId.Length)]}…");
                    await _urClient.RemoveClientAsync(token, old.ClientId, ct);
                }
                else if (existingProxies.Count > 1 && !planPro)
                {
                    Emit("hunt_error", "error", "检测到账号存在多个活跃代理，已拦截自动替换以保护其他设备连接");
                    return;
                }
                else
                {
                    Emit("hunt_error", "error", $"代理槽位已满（{existingProxies.Count}/{slotLimit}），请先释放旧代理或勾选「自动替换旧代理」");
                    return;
                }
            }

            // Step 2: Enumerate providers in fixed mode
            var candidates = new Queue<ProviderCandidate>();
            if (req.Mode == "fixed")
            {
                Emit("info", "info", $"正在枚举 {countryLabel} 可用住宅节点并过滤坏批次…");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rawAll = new List<ProviderCandidate>();
                for (var page = 0; page < 5 && !ct.IsCancellationRequested; page++)
                {
                    try
                    {
                        var pageItems = await _urClient.FindProvidersAsync(token, req.CountryLocationId, seen, 200, ct);
                        if (pageItems.Count == 0) break;
                        foreach (var item in pageItems)
                        {
                            if (seen.Add(item.ClientId)) rawAll.Add(item);
                        }
                        if (pageItems.Count < 200) break;
                    }
                    catch (URNetworkApiException ex)
                    {
                        Emit("warn", "warn", $"枚举提供商部分失败（{ex.Message}），将使用已获取列表或切换国家单出口模式");
                        break;
                    }
                }

                var preferredIsp = req.Isps.FirstOrDefault();
                var filtered = _cache.FilterAndSort(rawAll, req.CountryCode, req.Region, preferredIsp, req.SkipCached);
                foreach (var c in filtered) candidates.Enqueue(c);
                Stats = Stats with { CandidatesTotal = filtered.Count };
                Emit("candidates_ready", "info",
                    $"筛选出 {filtered.Count} 个候选节点（原始 {rawAll.Count} 个，已跳过黑名单/坏批次/缓存节点）",
                    new { total = rawAll.Count, filtered = filtered.Count });
            }

            // Step 3: Roll / Screen / Lock loop
            for (var attempt = 1; attempt <= req.MaxAttempts && !ct.IsCancellationRequested; attempt++)
            {
                ProviderCandidate? cand = null;
                while (candidates.Count > 0)
                {
                    var next = candidates.Dequeue();
                    if (_cache.IsBadBatch(next.ClientId))
                        continue;
                    cand = next;
                    break;
                }

                var useProviderId = req.Mode == "fixed" ? cand?.ClientId : null;
                var candLabel = useProviderId is not null
                    ? $"节点 {useProviderId[..Math.Min(8, useProviderId.Length)]} ({cand?.City ?? cand?.Region ?? req.CountryCode})"
                    : $"随机单出口 ({req.CountryCode})";

                Stats = Stats with { Attempts = attempt };
                Emit("attempt_started", "info", $"[{attempt}/{req.MaxAttempts}] 正在创建代理 · {candLabel}",
                    new { attempt, max = req.MaxAttempts, provider_id = useProviderId, stats = Stats });

                // Proactive rate-limit pacing (Free: 5/min => 12.2s, Pro: 20/min => 3.1s)
                await WaitPacingAsync(planPro, ct);

                ProxyEndpoint created;
                try
                {
                    created = await CreateProxyWithCooldownAsync(
                        token, req.CountryLocationId, useProviderId,
                        $"URHomeProxy · {req.CountryCode}", attempt, ct);
                    _lastCreatedUnconfirmedClientId = created.ClientId;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (URNetworkApiException ex) when (ex.Kind == "auth")
                {
                    Emit("hunt_error", "error", $"账号凭证已失效：{ex.Message}，请重新登录");
                    return;
                }
                catch (URNetworkApiException ex)
                {
                    Emit("warn", "warn", $"创建代理失败（{ex.Message}），尝试下一个…");
                    continue;
                }

                // Warmup delay so URnetwork proxy routes stabilize before probing
                if (req.WarmupSeconds > 0)
                {
                    Emit("phase", "info", $"代理已建立 ({created.ProxyHost}:{created.HttpProxyPort})，预热 {req.WarmupSeconds} 秒…");
                    await Task.Delay(TimeSpan.FromSeconds(req.WarmupSeconds), ct);
                }

                // Run 5-stage residential analysis
                var eval = await _analyzer.AnalyzeAsync(created, req, runAllDiagnostics: false, onStage: stage =>
                {
                    var lvl = stage.Status == "pass" ? "ok" : stage.Status == "fail" ? "warn" : "info";
                    Emit("stage", lvl, $"  ├─ [{stage.Stage}] {stage.Summary}", new { attempt, stage });
                    return Task.CompletedTask;
                }, ct: ct);

                if (eval.Passed && eval.ExitIp is not null)
                {
                    // Stage 5: Stability re-verification (anti-drift lock check)
                    var confirmOk = true;
                    string? confirmFailReason = null;
                    if (req.ConfirmWaitSec > 0)
                    {
                        Emit("phase", "ok", $"候选 {eval.ExitIp} 初审全部通过！等待 {req.ConfirmWaitSec} 秒进行防漂移锁定复测…");
                        await Task.Delay(TimeSpan.FromSeconds(req.ConfirmWaitSec), ct);

                        for (var k = 1; k <= 3; k++)
                        {
                            try
                            {
                                var (ipAgain, _) = await _analyzer.QuickExitProbeAsync(created, ct);
                                if (!string.Equals(ipAgain, eval.ExitIp, StringComparison.OrdinalIgnoreCase))
                                {
                                    confirmOk = false;
                                    confirmFailReason = $"锁定复测第 {k} 次发生出口漂移：{eval.ExitIp} -> {ipAgain ?? "无响应"}";
                                    break;
                                }
                            }
                            catch (Exception ex)
                            {
                                confirmOk = false;
                                confirmFailReason = $"锁定复测第 {k} 次连通中断：{ex.Message}";
                                break;
                            }
                        }
                    }

                    if (confirmOk)
                    {
                        _lastCreatedUnconfirmedClientId = null;
                        _cache.MarkQualifiedBatch(useProviderId);
                        _cache.Record(useProviderId, req.CountryCode, "qualified", $"纯净度 {eval.PurityScore}");

                        var cc = eval.CountryCode ?? req.CountryCode;
                        var locked = new LockedResidentialResult(
                            Guid.NewGuid().ToString("N")[..12],
                            DateTimeOffset.UtcNow,
                            eval.ExitIp,
                            cc,
                            CountryCatalog.GetChineseName(cc, req.CountryName),
                            eval.Region,
                            eval.City,
                            eval.Isp,
                            eval.Org,
                            eval.Asn,
                            Math.Round(eval.LatencyMs, 1),
                            eval.PurityScore,
                            eval.IsResidential,
                            eval.IsNative,
                            eval.SingleExitProbes,
                            eval.Diagnostics,
                            eval.Stages,
                            created);

                        lock (_stateLock)
                        {
                            LockedResult = locked;
                            Stats = Stats with { Qualified = Stats.Qualified + 1 };
                        }

                        Emit("hunt_succeeded", "ok",
                            $"🎉 成功锁定{locked.CountryName}家宽：{locked.Ip} · {locked.Isp ?? "住宅宽带"} · 纯净度 {locked.PurityScore}/100 · {locked.LatencyMs:F0}ms",
                            locked);

                        if (OnLockedAsync is not null)
                        {
                            try { await OnLockedAsync(locked, req); }
                            catch (Exception ex) { Emit("warn", "warn", $"自动启动本地代理失败：{ex.Message}"); }
                        }
                        return;
                    }

                    eval = eval with { Passed = false, Verdict = "unstable", Reason = confirmFailReason ?? "复测失败" };
                }

                // Rejected: delete proxy immediately to free slot, cache bad provider, update stats
                await SafeRemoveProxyAsync(token, created.ClientId);
                _lastCreatedUnconfirmedClientId = null;

                if (useProviderId is not null)
                {
                    _cache.Record(useProviderId, req.CountryCode, eval.Verdict, eval.Reason);
                    if (eval.Verdict is "datacenter" or "blacklist" or "high_risk" or "dead")
                        _cache.MarkBadBatch(useProviderId);
                }

                var verdictMap = new Dictionary<string, int>(Stats.ByVerdict);
                var vKey = verdictMap.ContainsKey(eval.Verdict) ? eval.Verdict : "detector_failed";
                verdictMap[vKey] = verdictMap[vKey] + 1;
                Stats = Stats with { Rejected = Stats.Rejected + 1, ByVerdict = verdictMap };

                Emit("attempt_rejected", "warn",
                    $"[{attempt}/{req.MaxAttempts}] 已淘汰并释放：{eval.Reason}",
                    new { attempt, verdict = eval.Verdict, reason = eval.Reason, ip = eval.ExitIp, stats = Stats });
            }

            if (!ct.IsCancellationRequested)
            {
                Emit("hunt_exhausted", "warn",
                    $"已尝试 {Stats.Attempts} 次仍未命中满足条件的家宽，可放宽风险分/原生要求或重试",
                    new { stats = Stats });
            }
        }
        catch (OperationCanceledException)
        {
            if (!string.IsNullOrEmpty(_lastCreatedUnconfirmedClientId))
            {
                await SafeRemoveProxyAsync(token, _lastCreatedUnconfirmedClientId);
                _lastCreatedUnconfirmedClientId = null;
            }
        }
        catch (Exception ex)
        {
            Emit("hunt_error", "error", $"优选引擎异常：{ex.Message}");
        }
        finally
        {
            lock (_stateLock)
            {
                IsRunning = false;
                EndedAt = DateTimeOffset.UtcNow;
            }
            Emit("state", "info", "优选任务结束", new { running = false, stats = Stats });
        }
    }

    private async Task WaitPacingAsync(bool planPro, CancellationToken ct)
    {
        var minInterval = planPro ? TimeSpan.FromSeconds(3.2) : TimeSpan.FromSeconds(12.2);
        var elapsed = DateTimeOffset.UtcNow - _lastCreateTime;
        if (elapsed < minInterval && _lastCreateTime != DateTimeOffset.MinValue)
        {
            var wait = minInterval - elapsed;
            Emit("pacing", "info", $"遵循 URnetwork 频率限制，智能等待 {wait.TotalSeconds:F1} 秒…");
            await Task.Delay(wait, ct);
        }
    }

    private async Task<ProxyEndpoint> CreateProxyWithCooldownAsync(
        string token, string locationId, string? providerId, string desc, int attempt, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _lastCreateTime = DateTimeOffset.UtcNow;
                return await _urClient.CreateProxyAsync(token, locationId, providerId, desc, ct);
            }
            catch (URNetworkApiException ex) when (ex.Kind == "rate_limit")
            {
                const int cooldown = 65;
                Emit("rate_limited", "warn", $"触发 URnetwork 每分钟 5 次建代理限流，冷却等待 {cooldown} 秒后自动继续…",
                    new { attempt, cooldown_seconds = cooldown });
                await Task.Delay(TimeSpan.FromSeconds(cooldown), ct);
            }
        }
    }

    private async Task SafeRemoveProxyAsync(string token, string clientId)
    {
        try { await _urClient.RemoveClientAsync(token, clientId); }
        catch (Exception ex) { Emit("warn", "warn", $"释放淘汰代理失败：{ex.Message}"); }
    }
}
