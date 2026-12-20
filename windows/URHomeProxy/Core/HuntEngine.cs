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

    private readonly ConcurrentDictionary<string, string> _unconfirmedByAccount = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastCreateByAccount = new(StringComparer.OrdinalIgnoreCase);
    private List<AccountPoolItem> _lastHuntAccounts = [];
    private TaskCompletionSource<ContinueDecision>? _continueTcs;

    public bool IsRunning { get; private set; }
    public bool AwaitingContinue { get; private set; }
    public HuntCheckpointInfo? PendingCheckpoint { get; private set; }
    public HuntRequest? CurrentRequest { get; private set; }
    public LockedResidentialResult? LockedResult { get; private set; }
    public HuntStats Stats { get; private set; } = FreshStats();
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }

    public Func<LockedResidentialResult, HuntRequest, Task>? OnLockedAsync { get; set; }
    public Func<string, string, string, Task>? OnNotifyAsync { get; set; }

    public bool SubmitContinueDecision(ContinueDecision decision)
    {
        TaskCompletionSource<ContinueDecision>? tcs;
        lock (_stateLock)
        {
            tcs = _continueTcs;
            if (tcs is null || !AwaitingContinue) return false;
        }
        return tcs.TrySetResult(decision);
    }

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
            while (_recentEvents.Count > 300) _recentEvents.Dequeue();
        }
        foreach (var sub in _subscribers.Values)
        {
            try { sub(ev); } catch { }
        }
    }

    public async Task<(ProxyEndpoint Proxy, DetectorEvaluationResult Eval)?> InspectActiveProxyAsync(
        string token,
        HuntRequest? criteria = null,
        string? accountId = null,
        string? accountName = null,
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
            var tier = LockedResidentialResult.ComputePurityTier(eval.PurityScore, eval.IsResidential);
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
                active,
                tier,
                eval.SpeedKbps,
                accountId,
                accountName);
            SetLockedResult(locked);
            Emit("inspect_done", "ok", $"当前代理已通过家宽检测：{eval.ExitIp}（{eval.Isp}，{tier} {eval.PurityScore}/100）", locked);
        }
        else
        {
            Emit("inspect_done", "warn", $"当前代理未通过家宽标准：{eval.Reason}", eval);
        }

        return (active, eval);
    }

    public async Task<LockedResidentialResult?> ReconnectFavoriteAsync(
        AccountPoolItem account,
        FavoriteNode fav,
        HuntRequest? criteria = null,
        CancellationToken ct = default)
    {
        var req = criteria ?? new HuntRequest
        {
            CountryLocationId = fav.CountryLocationId,
            CountryCode = fav.CountryCode,
            CountryName = fav.CountryName,
            Mode = "fixed",
            RequireResidential = true,
            RequireCleanBlacklist = true,
            RequireNotProxy = true,
            FraudMax = Math.Max(30, 100 - fav.PurityScore + 10),
            AutoConnectProxy = true,
            AutoEnableSystemProxy = false
        };

        Emit("info", "info", $"正在秒回连收藏家宽：{fav.LastIp} ({fav.CountryName} · {fav.Isp ?? "住宅"})…");
        var (existing, isPro) = await _urClient.ListProxiesAsync(account.Token, ct);
        account.PlanPro = account.PlanPro || isPro;
        var slotLimit = account.PlanPro ? 20 : 1;
        if (existing.Count >= slotLimit && !account.PlanPro && existing.Count == 1)
        {
            await _urClient.RemoveClientAsync(account.Token, existing[0].ClientId, ct);
        }

        await WaitPacingAsync(account.Id, account.PlanPro, ct);
        var created = await CreateProxyWithCooldownAsync(
            account.Token, account.Id, fav.CountryLocationId, fav.ProviderClientId,
            $"URHomeProxy · {fav.CountryCode}", 1, false, ct);

        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        var eval = await _analyzer.AnalyzeAsync(created, req, runAllDiagnostics: false, onStage: stage =>
        {
            var lvl = stage.Status == "pass" ? "ok" : stage.Status == "fail" ? "warn" : "info";
            Emit("stage", lvl, $"  ├─ [{stage.Stage}] {stage.Summary}");
            return Task.CompletedTask;
        }, ct: ct);

        if (!eval.Passed || eval.ExitIp is null)
        {
            await SafeRemoveProxyAsync(account.Token, created.ClientId);
            Emit("warn", "warn", $"收藏节点暂不可用或未达标（{eval.Reason}）");
            return null;
        }

        var cc = eval.CountryCode ?? fav.CountryCode;
        var tier = LockedResidentialResult.ComputePurityTier(eval.PurityScore, eval.IsResidential);
        var locked = new LockedResidentialResult(
            Guid.NewGuid().ToString("N")[..12],
            DateTimeOffset.UtcNow,
            eval.ExitIp,
            cc,
            CountryCatalog.GetChineseName(cc, fav.CountryName),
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
            created,
            tier,
            eval.SpeedKbps,
            account.Id,
            account.Name);

        SetLockedResult(locked);
        _cache.Record(fav.ProviderClientId, cc, "qualified", $"{tier} {eval.PurityScore}");
        Emit("hunt_succeeded", "ok", $"⚡ 已秒回连收藏家宽：{locked.Ip} · {locked.Isp ?? "住宅宽带"} · {tier}", locked);

        if (OnLockedAsync is not null)
            await OnLockedAsync(locked, req);

        return locked;
    }

    public Task StartHuntAsync(string token, bool planPro, HuntRequest request)
    {
        var single = new AccountPoolItem
        {
            Id = "default",
            Name = "主账号",
            Token = token,
            PlanPro = planPro
        };
        return StartHuntWithAccountsAsync([single], request);
    }

    public Task StartHuntWithAccountsAsync(IReadOnlyList<AccountPoolItem> accounts, HuntRequest request)
    {
        lock (_stateLock)
        {
            if (IsRunning) throw new InvalidOperationException("家宽优选任务正在运行中");
            if (accounts.Count == 0 || accounts.All(a => string.IsNullOrWhiteSpace(a.Token)))
                throw new ArgumentException("请先连接至少一个 URnetwork 账号");
            if (string.IsNullOrWhiteSpace(request.CountryLocationId))
                throw new ArgumentException("请先选择目标国家或州/城市");

            var validAccounts = accounts.Where(a => !string.IsNullOrWhiteSpace(a.Token)).Take(4).ToList();
            IsRunning = true;
            AwaitingContinue = false;
            PendingCheckpoint = null;
            _continueTcs = null;
            CurrentRequest = request;
            _lastHuntAccounts = validAccounts;
            _unconfirmedByAccount.Clear();
            Stats = FreshStats();
            StartedAt = DateTimeOffset.UtcNow;
            EndedAt = null;
            _huntCts = new CancellationTokenSource();
            var ct = _huntCts.Token;
            _huntTask = Task.Run(() => RunHuntOrchestratorAsync(validAccounts, request, ct));
        }
        return Task.CompletedTask;
    }

    public async Task StopHuntAsync(string? token = null)
    {
        CancellationTokenSource? cts;
        Task? runningTask;
        TaskCompletionSource<ContinueDecision>? continueTcs;
        List<AccountPoolItem> accounts;
        List<KeyValuePair<string, string>> stale;

        lock (_stateLock)
        {
            cts = _huntCts;
            runningTask = _huntTask;
            continueTcs = _continueTcs;
            accounts = _lastHuntAccounts.ToList();
        }

        continueTcs?.TrySetResult(new ContinueDecision(false));

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (runningTask is not null)
        {
            try { await runningTask.WaitAsync(TimeSpan.FromSeconds(6)); } catch { }
        }

        stale = _unconfirmedByAccount.ToList();
        _unconfirmedByAccount.Clear();
        foreach (var kv in stale)
        {
            var accToken = accounts.FirstOrDefault(a => a.Id == kv.Key)?.Token ?? token;
            if (!string.IsNullOrEmpty(accToken) && !string.IsNullOrEmpty(kv.Value))
            {
                try
                {
                    await _urClient.RemoveClientAsync(accToken, kv.Value);
                    Emit("info", "info", $"已清理未确认的临时代理槽位 {kv.Value[..Math.Min(8, kv.Value.Length)]}");
                }
                catch { }
            }
        }

        lock (_stateLock)
        {
            IsRunning = false;
            AwaitingContinue = false;
            PendingCheckpoint = null;
            _continueTcs = null;
            EndedAt ??= DateTimeOffset.UtcNow;
        }
        Emit("hunt_stopped", "warn", "家宽优选已停止");
    }

    private async Task RunHuntOrchestratorAsync(List<AccountPoolItem> accounts, HuntRequest req, CancellationToken ct)
    {
        _cache.ResetBatchTracker();
        var activeMode = req.Mode;
        var countryLabel = $"{req.CountryName} ({req.CountryCode})";
        var workerAccounts = req.ParallelMultiAccount && accounts.Count >= 2 ? accounts : [accounts[0]];
        var modeLabel = activeMode switch
        {
            "pro_native" => "Pro 原生独占家宽秒锁",
            "random" => "单出口国家抽卡",
            _ => "固定节点锁定（流式翻页）"
        };

        var policyLabel = req.OnBatchExhausted?.ToLowerInvariant() switch
        {
            "auto" => "无限续航",
            "stop" => "到限停止",
            _ => "满轮询问"
        };
        Emit("hunt_started", "info",
            $"开始优选 {countryLabel} · 模式={modeLabel} · 并发账号={workerAccounts.Count} · 每批 {req.MaxAttempts} 轮（{policyLabel}）",
            new { request = req, workers = workerAccounts.Count });

        try
        {
            // Step 1: Prepare slots on all participating accounts
            var readyAccounts = new List<AccountPoolItem>();
            foreach (var acc in workerAccounts)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var (existingProxies, detectedPro) = await _urClient.ListProxiesAsync(acc.Token, ct);
                    acc.PlanPro = acc.PlanPro || detectedPro;
                    var slotLimit = acc.PlanPro ? 20 : 1;

                    if (existingProxies.Count >= slotLimit)
                    {
                        if (!acc.PlanPro && existingProxies.Count == 1 && req.ReplaceExistingProxy)
                        {
                            var old = existingProxies[0];
                            Emit("info", "warn", $"[{acc.Name}] 免费账号仅 1 个槽位，正在自动释放旧代理 {old.ClientId[..Math.Min(8, old.ClientId.Length)]}…");
                            await _urClient.RemoveClientAsync(acc.Token, old.ClientId, ct);
                        }
                        else if (existingProxies.Count > 1 && !acc.PlanPro)
                        {
                            Emit("warn", "warn", $"[{acc.Name}] 检测到多个活跃代理，跳过自动替换以保护其他设备");
                            continue;
                        }
                        else
                        {
                            Emit("warn", "warn", $"[{acc.Name}] 槽位已满（{existingProxies.Count}/{slotLimit}），跳过此账号");
                            continue;
                        }
                    }
                    readyAccounts.Add(acc);
                }
                catch (URNetworkApiException ex)
                {
                    Emit("warn", "warn", $"[{acc.Name}] 读取槽位失败：{ex.Message}");
                }
            }

            if (readyAccounts.Count == 0)
            {
                Emit("hunt_error", "error", "没有可用代理槽位的账号，请先释放旧代理或重新登录");
                return;
            }

            // Step 2: Optional Pro Native Residential Lock attempt before falling back to fixed enumeration
            if (activeMode == "pro_native")
            {
                var proAcc = readyAccounts.FirstOrDefault(a => a.PlanPro) ?? readyAccounts[0];
                if (proAcc.PlanPro && req.UseProNativeResidentialLock)
                {
                    Emit("phase", "info", $"[{proAcc.Name}] 正在尝试 UR Pro 原生独占家宽硬件锁 (exit_class=residential, strict)…");
                    try
                    {
                        var created = await CreateProxyWithCooldownAsync(
                            proAcc.Token, proAcc.Id, req.CountryLocationId, null,
                            $"URHomeProxy-Pro · {req.CountryCode}", 1, proNativeResidentialLock: true, ct);
                        _unconfirmedByAccount[proAcc.Id] = created.ClientId;

                        var locked = await EvaluateAndConfirmAsync(proAcc, created, null, req, 1, Math.Max(1, req.MaxAttempts), ct);
                        if (locked is not null)
                        {
                            await FinalizeSuccessAsync(locked, req);
                            return;
                        }
                        await SafeRemoveProxyAsync(proAcc.Token, created.ClientId);
                        _unconfirmedByAccount.TryRemove(proAcc.Id, out _);
                        Emit("warn", "warn", "Pro 原生锁返回出口未通过自定义纯净度/测速标准，自动无缝切换为枚举优选模式…");
                    }
                    catch (URNetworkApiException ex) when (ex.Kind is "no_pro_supply" or "upgrade_required")
                    {
                        Emit("warn", "warn", $"Pro 原生锁不可用（{ex.Message}），自动无缝回退到固定节点枚举模式…");
                    }
                }
                else
                {
                    Emit("info", "info", "当前账号非 UR Pro 套餐，自动使用「固定节点锁定 + 流式翻页」模式优选家宽");
                }
                activeMode = "fixed";
            }

            // Step 3: Shared streaming candidate pool (breaks past v1.0.0's 5-page cap!)
            var pool = new StreamingCandidatePool(_urClient, _cache, req, readyAccounts[0].Token, Emit);
            if (activeMode == "fixed")
            {
                Emit("info", "info", $"正在拉取 {countryLabel} 住宅候选节点（支持流式按需继续翻页）…");
                var added = await pool.FetchMorePagesAsync(initialPages: 4, ct);
                lock (_stateLock) Stats = Stats with { CandidatesTotal = pool.TotalKept };
                Emit("candidates_ready", "info",
                    $"首轮筛选出 {added} 个优质候选（已自动前置历史家宽、降权机房重灾城市与拥挤批次；池耗尽时自动继续翻页）",
                    new { total = pool.TotalRaw, filtered = pool.TotalKept });
            }

            // Step 4: Single or Multi-Account Parallel Hunt Loop with Batch Checkpoints
            var batchSize = Math.Max(1, req.MaxAttempts);
            var currentLimit = batchSize;
            var unlimited = string.Equals(req.OnBatchExhausted, "auto", StringComparison.OrdinalIgnoreCase);
            var stopOnLimit = string.Equals(req.OnBatchExhausted, "stop", StringComparison.OrdinalIgnoreCase);
            var attemptsUsed = 0;
            var attemptLock = new object();
            LockedResidentialResult? winner = null;
            var winnerLock = new object();

            int? TryClaimAttempt()
            {
                lock (attemptLock)
                {
                    if (attemptsUsed >= currentLimit) return null;
                    attemptsUsed++;
                    return attemptsUsed;
                }
            }

            bool HasReachedLimit()
            {
                lock (attemptLock) return attemptsUsed >= currentLimit;
            }

            while (!ct.IsCancellationRequested && winner is null)
            {
                using var winnerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var poolEmptyInBatch = 0;

                async Task RunWorkerAsync(AccountPoolItem acc)
                {
                    var wct = winnerCts.Token;
                    while (!wct.IsCancellationRequested)
                    {
                        if (HasReachedLimit()) break;

                        ProviderCandidate? cand = null;
                        if (activeMode == "fixed")
                        {
                            cand = await pool.DequeueNextAsync(wct);
                            if (cand is null)
                            {
                                Interlocked.Exchange(ref poolEmptyInBatch, 1);
                                break;
                            }
                            lock (_stateLock)
                            {
                                if (pool.TotalKept > Stats.CandidatesTotal)
                                    Stats = Stats with { CandidatesTotal = pool.TotalKept };
                            }
                        }

                        var attemptOpt = TryClaimAttempt();
                        if (!attemptOpt.HasValue) break;
                        var attempt = attemptOpt.Value;

                        var useProviderId = activeMode == "fixed" ? cand?.ClientId : null;
                        var accTag = readyAccounts.Count > 1 ? $"[{acc.Name}] " : "";
                        var candLabel = useProviderId is not null
                            ? $"节点 {useProviderId[..Math.Min(8, useProviderId.Length)]} ({cand?.City ?? cand?.Region ?? req.CountryCode})"
                            : $"随机单出口 ({req.CountryCode})";

                        lock (_stateLock) Stats = Stats with { Attempts = Math.Max(Stats.Attempts, attempt) };
                        Emit("attempt_started", "info", $"{accTag}[{attempt}/{currentLimit}] 正在创建代理 · {candLabel}",
                            new { attempt, max = currentLimit, provider_id = useProviderId, account = acc.Name, stats = Stats });

                        try
                        {
                            await WaitPacingAsync(acc.Id, acc.PlanPro, wct);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }

                        ProxyEndpoint created;
                        try
                        {
                            created = await CreateProxyWithCooldownAsync(
                                acc.Token, acc.Id, req.CountryLocationId, useProviderId,
                                $"URHomeProxy · {req.CountryCode}", attempt, false, wct);
                            _unconfirmedByAccount[acc.Id] = created.ClientId;
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (URNetworkApiException ex) when (ex.Kind == "auth")
                        {
                            Emit("warn", "error", $"{accTag}账号凭证失效：{ex.Message}，停止该协程");
                            return;
                        }
                        catch (URNetworkApiException ex)
                        {
                            Emit("warn", "warn", $"{accTag}创建代理失败（{ex.Message}），继续下一个…");
                            continue;
                        }

                        try
                        {
                            var locked = await EvaluateAndConfirmAsync(acc, created, useProviderId, req, attempt, currentLimit, wct);
                            if (locked is not null)
                            {
                                var won = false;
                                lock (winnerLock)
                                {
                                    if (winner is null)
                                    {
                                        winner = locked;
                                        won = true;
                                    }
                                }
                                if (won)
                                {
                                    _unconfirmedByAccount.TryRemove(acc.Id, out _);
                                    winnerCts.Cancel();
                                    return;
                                }
                                await SafeRemoveProxyAsync(acc.Token, created.ClientId);
                                _unconfirmedByAccount.TryRemove(acc.Id, out _);
                                return;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            await SafeRemoveProxyAsync(acc.Token, created.ClientId);
                            _unconfirmedByAccount.TryRemove(acc.Id, out _);
                            return;
                        }

                        await SafeRemoveProxyAsync(acc.Token, created.ClientId);
                        _unconfirmedByAccount.TryRemove(acc.Id, out _);
                    }
                }

                await Task.WhenAll(readyAccounts.Select(RunWorkerAsync));

                if (winner is not null)
                {
                    await FinalizeSuccessAsync(winner, req);
                    return;
                }

                if (ct.IsCancellationRequested)
                    break;

                if (activeMode == "fixed" && (pool.IsExhausted || poolEmptyInBatch == 1))
                {
                    Emit("hunt_exhausted", "warn",
                        $"该地区在线候选节点已全部扫描完毕（共尝试 {Stats.Attempts} 次，扫描候选 {pool.TotalRaw} 个），未命中满足条件的家宽",
                        new { stats = Stats });
                    return;
                }

                if (unlimited)
                {
                    currentLimit += batchSize;
                    Emit("hunt_continued", "info",
                        $"已尝试 {attemptsUsed} 次暂未命中，无限续航模式自动继续第 {attemptsUsed + 1} ~ {currentLimit} 轮…",
                        new { attempts = attemptsUsed, current_limit = currentLimit });
                    continue;
                }

                if (stopOnLimit)
                {
                    Emit("hunt_exhausted", "warn",
                        $"已尝试 {Stats.Attempts} 次仍未命中满足条件的家宽（已扫描候选 {pool.TotalRaw} 个），可切换目标州/城市或放宽风险分/测速门槛",
                        new { stats = Stats });
                    return;
                }

                // Batch Checkpoint: Ask user whether to continue
                var cp = BuildCheckpointInfo(attemptsUsed, currentLimit, batchSize, pool, req);
                var tcs = new TaskCompletionSource<ContinueDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_stateLock)
                {
                    AwaitingContinue = true;
                    PendingCheckpoint = cp;
                    _continueTcs = tcs;
                }

                Emit("hunt_checkpoint", "warn",
                    $"⏸ 已尝试 {attemptsUsed} 轮仍未命中家宽（{cp.Summary}），已暂停保留候选池，等待你决定是否继续…",
                    cp);

                if (OnNotifyAsync is not null)
                {
                    var notifyTitle = $"URHomeProxy 暂停等待确认（{req.CountryName}）";
                    var notifyBody = $"已尝试 {attemptsUsed} 轮未出家宽，已扫描 {pool.TotalRaw} 个节点。\n{cp.Summary}\n请回到控制台选择继续或停止。";
                    _ = Task.Run(async () =>
                    {
                        try { await OnNotifyAsync("checkpoint", notifyTitle, notifyBody); } catch { }
                    });
                }

                ContinueDecision decision;
                using (ct.Register(() => tcs.TrySetResult(new ContinueDecision(false))))
                {
                    decision = await tcs.Task;
                }

                lock (_stateLock)
                {
                    AwaitingContinue = false;
                    PendingCheckpoint = null;
                    _continueTcs = null;
                }

                if (!decision.Continue || ct.IsCancellationRequested)
                {
                    Emit("hunt_exhausted", "warn",
                        $"已在第 {attemptsUsed} 轮后停止优选（已扫描候选 {pool.TotalRaw} 个）",
                        new { stats = Stats });
                    return;
                }

                if (decision.RelaxCriteria)
                {
                    var relaxedNotes = ApplySmartRelax(req);
                    if (relaxedNotes.Count > 0)
                        Emit("info", "info", $"✨ 已自动放宽条件：{string.Join("，", relaxedNotes)}");
                }

                if (decision.Unlimited)
                {
                    unlimited = true;
                    Emit("info", "info", "♾ 已切换为无限续航模式，将持续筛选直到命中家宽或候选池耗尽");
                }

                var extra = decision.ExtraRounds > 0 ? decision.ExtraRounds : batchSize;
                currentLimit += extra;
                Emit("hunt_continued", "info",
                    $"▶ 继续第 {attemptsUsed + 1} ~ {currentLimit} 轮优选（保留现有候选池，已扫描 {pool.TotalRaw} 个）…",
                    new { attempts = attemptsUsed, current_limit = currentLimit, unlimited, relaxed = decision.RelaxCriteria });
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var kv in _unconfirmedByAccount.ToList())
            {
                var accToken = accounts.FirstOrDefault(a => a.Id == kv.Key)?.Token;
                if (!string.IsNullOrEmpty(accToken))
                    await SafeRemoveProxyAsync(accToken, kv.Value);
                _unconfirmedByAccount.TryRemove(kv.Key, out _);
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
                AwaitingContinue = false;
                PendingCheckpoint = null;
                _continueTcs = null;
                EndedAt = DateTimeOffset.UtcNow;
            }
            Emit("state", "info", "优选任务结束", new { running = false, stats = Stats });
        }
    }

    private async Task<LockedResidentialResult?> EvaluateAndConfirmAsync(
        AccountPoolItem acc,
        ProxyEndpoint created,
        string? useProviderId,
        HuntRequest req,
        int attempt,
        int currentLimit,
        CancellationToken ct)
    {
        if (req.WarmupSeconds > 0)
        {
            Emit("phase", "info", $"[{acc.Name}] 代理已建立 ({created.ProxyHost}:{created.HttpProxyPort})，预热 {req.WarmupSeconds} 秒…");
            await Task.Delay(TimeSpan.FromSeconds(req.WarmupSeconds), ct);
        }

        var eval = await _analyzer.AnalyzeAsync(created, req, runAllDiagnostics: false, onStage: stage =>
        {
            var lvl = stage.Status == "pass" ? "ok" : stage.Status == "fail" ? "warn" : "info";
            Emit("stage", lvl, $"  ├─ [{stage.Stage}] {stage.Summary}", new { attempt, stage, account = acc.Name });
            return Task.CompletedTask;
        }, ct: ct);

        if (eval.Passed && eval.ExitIp is not null)
        {
            var confirmOk = true;
            string? confirmFailReason = null;
            if (req.ConfirmWaitSec > 0)
            {
                Emit("phase", "ok", $"[{acc.Name}] 候选 {eval.ExitIp} 初审通过！等待 {req.ConfirmWaitSec} 秒防漂移锁定复测…");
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
                _cache.MarkQualifiedBatch(useProviderId);
                _cache.Record(useProviderId, req.CountryCode, "qualified", $"纯净度 {eval.PurityScore}");

                var cc = eval.CountryCode ?? req.CountryCode;
                var tier = LockedResidentialResult.ComputePurityTier(eval.PurityScore, eval.IsResidential);
                return new LockedResidentialResult(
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
                    created with { ProviderClientId = useProviderId },
                    tier,
                    eval.SpeedKbps,
                    acc.Id,
                    acc.Name);
            }

            eval = eval with { Passed = false, Verdict = "unstable", Reason = confirmFailReason ?? "复测失败" };
        }

        if (useProviderId is not null)
        {
            _cache.Record(useProviderId, req.CountryCode, eval.Verdict, eval.Reason);
            if (eval.Verdict is "datacenter" or "blacklist" or "high_risk" or "dead")
                _cache.MarkBadBatch(useProviderId);
        }

        lock (_stateLock)
        {
            var verdictMap = new Dictionary<string, int>(Stats.ByVerdict);
            var vKey = verdictMap.ContainsKey(eval.Verdict) ? eval.Verdict : "detector_failed";
            verdictMap[vKey] = verdictMap[vKey] + 1;
            Stats = Stats with { Rejected = Stats.Rejected + 1, ByVerdict = verdictMap };
        }

        Emit("attempt_rejected", "warn",
            $"[{acc.Name}] [{attempt}/{currentLimit}] 已淘汰并释放：{eval.Reason}",
            new { attempt, verdict = eval.Verdict, reason = eval.Reason, ip = eval.ExitIp, stats = Stats });
        return null;
    }

    private async Task FinalizeSuccessAsync(LockedResidentialResult locked, HuntRequest req)
    {
        lock (_stateLock)
        {
            LockedResult = locked;
            Stats = Stats with { Qualified = Stats.Qualified + 1 };
        }

        var spdTag = locked.SpeedKbps.HasValue ? $" · {locked.SpeedKbps.Value:F0} KB/s" : "";
        Emit("hunt_succeeded", "ok",
            $"🎉 成功锁定{locked.CountryName}家宽：{locked.Ip} · {locked.Isp ?? "住宅宽带"} · {locked.PurityTier} ({locked.PurityScore}/100) · {locked.LatencyMs:F0}ms{spdTag}",
            locked);

        if (OnNotifyAsync is not null)
        {
            var title = $"✅ 已锁定{locked.CountryName}家宽：{locked.Ip}";
            var body = $"{locked.Isp ?? "住宅宽带"} · {locked.PurityTier} ({locked.PurityScore}/100)\n延迟 {locked.LatencyMs:F0}ms{spdTag}";
            _ = Task.Run(async () =>
            {
                try { await OnNotifyAsync("lock", title, body); } catch { }
            });
        }

        if (OnLockedAsync is not null)
        {
            try { await OnLockedAsync(locked, req); }
            catch (Exception ex) { Emit("warn", "warn", $"自动启动本地代理失败：{ex.Message}"); }
        }
    }

    private async Task WaitPacingAsync(string accountId, bool planPro, CancellationToken ct)
    {
        var minInterval = planPro ? TimeSpan.FromSeconds(3.2) : TimeSpan.FromSeconds(12.2);
        var last = _lastCreateByAccount.GetValueOrDefault(accountId, DateTimeOffset.MinValue);
        var elapsed = DateTimeOffset.UtcNow - last;
        if (elapsed < minInterval && last != DateTimeOffset.MinValue)
        {
            var wait = minInterval - elapsed;
            Emit("pacing", "info", $"遵循 URnetwork 频率限制，智能等待 {wait.TotalSeconds:F1} 秒…");
            await Task.Delay(wait, ct);
        }
    }

    private async Task<ProxyEndpoint> CreateProxyWithCooldownAsync(
        string token,
        string accountId,
        string locationId,
        string? providerId,
        string desc,
        int attempt,
        bool proNativeResidentialLock,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _lastCreateByAccount[accountId] = DateTimeOffset.UtcNow;
                return await _urClient.CreateProxyAsync(token, locationId, providerId, desc, proNativeResidentialLock, ct);
            }
            catch (URNetworkApiException ex) when (ex.Kind == "rate_limit")
            {
                const int cooldown = 65;
                Emit("rate_limited", "warn", $"触发 URnetwork 每分钟创建限流，冷却等待 {cooldown} 秒后自动继续…",
                    new { attempt, cooldown_seconds = cooldown });
                await Task.Delay(TimeSpan.FromSeconds(cooldown), ct);
            }
        }
    }

    private HuntCheckpointInfo BuildCheckpointInfo(
        int attemptsUsed,
        int currentLimit,
        int batchSize,
        StreamingCandidatePool pool,
        HuntRequest req)
    {
        Dictionary<string, int> byVerdict;
        lock (_stateLock) byVerdict = new Dictionary<string, int>(Stats.ByVerdict);

        var verdictNames = new (string Key, string Label)[]
        {
            ("datacenter", "机房"),
            ("high_risk", "高风险"),
            ("dead", "死节点"),
            ("unstable", "漂移/超速"),
            ("country_mismatch", "国家不符"),
            ("isp_mismatch", "运营商不符"),
            ("blacklist", "黑名单"),
            ("detector_failed", "检测受限"),
        };
        var parts = verdictNames
            .Select(v => (v.Label, Count: byVerdict.GetValueOrDefault(v.Key, 0)))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.Label} {x.Count}")
            .ToList();
        var summary = parts.Count > 0 ? string.Join(" / ", parts) : "暂无淘汰明细";

        var relaxHints = new List<string>();
        if (req.FraudMax < 60) relaxHints.Add($"风险上限 {req.FraudMax}→{Math.Min(60, req.FraudMax + 15)}");
        if (req.RequireNative) relaxHints.Add("取消强制原生");
        if (req.MinSpeedKbps > 0) relaxHints.Add("取消最低测速");
        if (req.LatencyMaxMs > 0 && req.LatencyMaxMs < 5000) relaxHints.Add($"延迟上限 {req.LatencyMaxMs}→5000ms");

        return new HuntCheckpointInfo(
            attemptsUsed,
            currentLimit,
            batchSize,
            pool.TotalRaw,
            pool.RemainingCount,
            byVerdict,
            summary,
            relaxHints.Count > 0,
            relaxHints.Count > 0 ? string.Join("，", relaxHints) : null);
    }

    private static List<string> ApplySmartRelax(HuntRequest req)
    {
        var notes = new List<string>();
        if (req.FraudMax < 60)
        {
            var next = Math.Min(60, req.FraudMax + 15);
            notes.Add($"风险分 {req.FraudMax}→{next}");
            req.FraudMax = next;
        }
        if (req.RequireNative)
        {
            notes.Add("允许广播 IP");
            req.RequireNative = false;
        }
        if (req.MinSpeedKbps > 0)
        {
            notes.Add("取消最低下载速率门槛");
            req.MinSpeedKbps = 0;
        }
        if (req.LatencyMaxMs > 0 && req.LatencyMaxMs < 5000)
        {
            notes.Add($"延迟上限 {req.LatencyMaxMs}→5000ms");
            req.LatencyMaxMs = 5000;
        }
        return notes;
    }

    private async Task SafeRemoveProxyAsync(string token, string clientId)
    {
        try { await _urClient.RemoveClientAsync(token, clientId); }
        catch (Exception ex) { Emit("warn", "warn", $"释放淘汰代理失败：{ex.Message}"); }
    }

    private sealed class StreamingCandidatePool(
        IURNetworkClient client,
        ProviderCache cache,
        HuntRequest req,
        string token,
        Action<string, string, string, object?> emit)
    {
        private const int MaxTotalScanned = 10000;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<ProviderCandidate> _queue = new();
        private bool _exhausted;

        public int TotalRaw { get; private set; }
        public int TotalKept { get; private set; }
        public int RemainingCount => _queue.Count;
        public bool IsExhausted => _exhausted && _queue.Count == 0;

        public async Task<int> FetchMorePagesAsync(int initialPages, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                return await FetchMorePagesLockedAsync(initialPages, ct);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<ProviderCandidate?> DequeueNextAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                while (true)
                {
                    if (_queue.Count < 5 && !_exhausted && _seen.Count < MaxTotalScanned)
                    {
                        var added = await FetchMorePagesLockedAsync(3, ct);
                        if (added > 0)
                            emit("info", "info", $"候选池即将耗尽，已自动向后流式翻页补充 {added} 个新节点（累计扫描 {TotalRaw} 个）", null);
                    }

                    if (_queue.Count == 0)
                        return null;

                    var next = _queue.Dequeue();
                    if (cache.IsBadBatch(next.ClientId))
                        continue;
                    return next;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<int> FetchMorePagesLockedAsync(int maxPages, CancellationToken ct)
        {
            if (_exhausted || _seen.Count >= MaxTotalScanned) return 0;
            var batchRaw = new List<ProviderCandidate>();
            var preferredIsp = req.Isps.FirstOrDefault();

            for (var page = 0; page < maxPages && !ct.IsCancellationRequested; page++)
            {
                try
                {
                    var items = await client.FindProvidersAsync(token, req.CountryLocationId, _seen, 200, ct);
                    if (items.Count == 0)
                    {
                        _exhausted = true;
                        break;
                    }
                    var newInPage = 0;
                    foreach (var item in items)
                    {
                        if (_seen.Add(item.ClientId))
                        {
                            batchRaw.Add(item);
                            newInPage++;
                        }
                    }
                    if (items.Count < 200 || newInPage == 0)
                    {
                        _exhausted = true;
                        break;
                    }
                }
                catch (URNetworkApiException ex)
                {
                    emit("warn", "warn", $"枚举提供商分页提示（{ex.Message}）", null);
                    _exhausted = true;
                    break;
                }
            }

            TotalRaw += batchRaw.Count;
            if (batchRaw.Count == 0) return 0;

            var filtered = cache.FilterAndSort(batchRaw, req.CountryCode, req.Region, preferredIsp, req.SkipCached);
            foreach (var c in filtered) _queue.Enqueue(c);
            TotalKept += filtered.Count;
            return filtered.Count;
        }
    }
}
