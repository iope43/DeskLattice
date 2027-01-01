using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

internal static class Preview19Checks
{
    private static readonly Regex PlaceholderRegex = new(@"\{\d+\}", RegexOptions.Compiled);

    internal static void RunAll(Action<bool, string> check)
    {
        string prevLang = I18n.ConfiguredSetting ?? I18n.CurrentCode;
        try
        {
            RunI18nChecks(check);
            RunConfigCompatibilityChecks(check);
            RunDpapiAndTranslationApiChecks(check);
            RunTranslationCacheAndBilingualExportChecks(check);
            RunInternationalLyricsAndSmartPriorityChecks(check);
            RunLongTextUiChecks(check);
        }
        finally
        {
            I18n.SetLanguage(prevLang, notify: false);
        }
    }

    private static void RunI18nChecks(Action<bool, string> check)
    {
        check(I18n.SupportedLanguages.Count == 10, "i18n supports all 10 initial languages");
        var zhCatalog = I18n.GetCatalog("zh-CN");
        check(zhCatalog.Count >= 340, $"zh-CN catalog loaded ({zhCatalog.Count} keys)");

        static string[] ExtractPlaceholders(string s) =>
            PlaceholderRegex.Matches(s).Select(m => m.Value).Distinct().OrderBy(v => v).ToArray();

        foreach (var lang in I18n.SupportedLanguages)
        {
            var cat = I18n.GetCatalog(lang.Code);
            var missing = zhCatalog.Keys.Where(k => !cat.ContainsKey(k)).ToArray();
            var empty = cat.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToArray();
            var badPlaceholders = zhCatalog
                .Where(kv => cat.TryGetValue(kv.Key, out var val) &&
                             !ExtractPlaceholders(kv.Value).SequenceEqual(ExtractPlaceholders(val)))
                .Select(kv => kv.Key)
                .ToArray();

            check(missing.Length == 0 && empty.Length == 0 && badPlaceholders.Length == 0,
                $"locale {lang.Code} has 100% key coverage ({cat.Count} keys), non-empty values, and matching placeholders" +
                (missing.Length > 0 ? $" [missing: {string.Join(",", missing.Take(5))}]" : "") +
                (badPlaceholders.Length > 0 ? $" [placeholders: {string.Join(",", badPlaceholders.Take(5))}]" : ""));
        }

        // System language detection + fallback to en-US for unsupported cultures
        check(I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("zh-CN")) == "zh-CN" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("zh-SG")) == "zh-CN" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("zh-TW")) == "zh-TW" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("zh-HK")) == "zh-TW" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("en-GB")) == "en-US" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("ja-JP")) == "ja-JP" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("ko-KR")) == "ko-KR" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("de-AT")) == "de-DE" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("fr-CA")) == "fr-FR" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("es-MX")) == "es-ES" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("pt-PT")) == "pt-BR" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("ru-RU")) == "ru-RU",
            "system culture maps regional variants to the 10 supported locales");

        check(I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("ar-SA")) == "en-US" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("sv-SE")) == "en-US" &&
              I18n.ResolveLanguage(null, CultureInfo.GetCultureInfo("hi-IN")) == "en-US",
            "unsupported system cultures fall back to en-US");

        check(I18n.ResolveLanguage("ja-JP", CultureInfo.GetCultureInfo("de-DE")) == "ja-JP",
            "manual UI language override takes precedence over system culture");

        // Built-in category localization vs custom user names
        var builtInGame = new FenceRecord { Id = "game", Title = "游戏" };
        var renamedGame = new FenceRecord { Id = "game", Title = "My Steam Vault" };
        var customZone = new FenceRecord { Id = "custom_proj", Title = "项目资料" };

        I18n.SetLanguage("en-US", notify: false);
        check(I18n.CategoryTitle(builtInGame) == "Games" &&
              I18n.CategoryTitle(renamedGame) == "My Steam Vault" &&
              I18n.CategoryTitle(customZone) == "项目资料",
            "en-US localizes built-in categories while preserving user-renamed and custom titles");

        I18n.SetLanguage("de-DE", notify: false);
        check(I18n.CategoryTitle(builtInGame) == "Spiele" &&
              I18n.CategoryTitle(renamedGame) == "My Steam Vault" &&
              I18n.CategoryTitle(customZone) == "项目资料",
            "de-DE localizes built-in categories while preserving user-renamed and custom titles");

        I18n.SetLanguage("ja-JP", notify: false);
        check(I18n.CategoryTitle(builtInGame) == "ゲーム" &&
              I18n.CategoryTitle(renamedGame) == "My Steam Vault",
            "ja-JP localizes built-in categories while preserving user-renamed titles");

        I18n.SetLanguage("zh-CN", notify: false);
        check(I18n.CategoryTitle(builtInGame) == "游戏", "zh-CN restores built-in Simplified Chinese title");
    }

    private static void RunConfigCompatibilityChecks(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("DeskLattice.P19Cfg.");
        try
        {
            string legacyPath = Path.Combine(dir.FullName, "layout.json");
            File.WriteAllText(legacyPath, """
            {
              "version": 3,
              "settings": {
                "boxOpacity": 0.14,
                "showBorders": true,
                "spotlightHotkey": "Alt+Space"
              },
              "fences": [
                { "id": "game", "title": "游戏" },
                { "id": "custom_1", "title": "个人项目" }
              ]
            }
            """);

            var loaded = LayoutStore.LoadFrom(legacyPath, out _);
            check(loaded.Settings.UiLanguage is null && Math.Abs(loaded.Settings.BoxOpacity - 0.14) < 0.001 &&
                  loaded.Fences.Count == 2 && loaded.Fences[1].Title == "个人项目",
                "legacy layout.json without uiLanguage loads cleanly with auto language");

            loaded.Settings.UiLanguage = "de-DE";
            LayoutStore.SaveTo(legacyPath, loaded);
            var reloaded = LayoutStore.LoadFrom(legacyPath, out _);
            check(reloaded.Settings.UiLanguage == "de-DE" && Math.Abs(reloaded.Settings.BoxOpacity - 0.14) < 0.001,
                "uiLanguage persists cleanly alongside existing layout.json fields");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void RunDpapiAndTranslationApiChecks(Action<bool, string> check)
    {
        // DPAPI round-trip & plaintext rejection
        const string secret = "sk-live-secret-9876543210-xyz";
        string cipher = DpapiSecretStore.Protect(secret);
        check(DpapiSecretStore.IsProtected(cipher) &&
              !cipher.Contains(secret, StringComparison.Ordinal) &&
              DpapiSecretStore.Unprotect(cipher) == secret &&
              DpapiSecretStore.Unprotect(secret) == "",
            "Windows DPAPI encrypts API key, hides plaintext, decrypts accurately, and rejects raw plaintext");

        // Config store defaults (online OFF by default, privacy not accepted, target follows software language)
        var dir = Directory.CreateTempSubdirectory("DeskLattice.P19Trans.");
        try
        {
            string cfgPath = Path.Combine(dir.FullName, "translation-config.json");
            var fresh = TranslationConfigStore.Load(cfgPath);
            check(fresh.ActiveKind == TranslationProviderKind.None &&
                  !fresh.OnlinePrivacyAccepted &&
                  fresh.TargetLanguage == I18n.AutoCode,
                "online translation defaults to OFF, privacy notice pending, target follows app language");

            // Save OpenAI, Gemini, and Custom OpenAI-compatible profiles; verify zero plaintext on disk
            TranslationConfigStore.UpsertProfile(fresh, TranslationProviderKind.OpenAI, "", "gpt-4o-mini", secret, cfgPath);
            TranslationConfigStore.UpsertProfile(fresh, TranslationProviderKind.Gemini, "", "gemini-2.5-flash", "gem-key-12345678", cfgPath);
            TranslationConfigStore.UpsertProfile(fresh, TranslationProviderKind.CustomOpenAi, "https://proxy.example.test/v1", "my-model-v2", "custom-key-87654321", cfgPath);

            string rawJson = File.ReadAllText(cfgPath, Encoding.UTF8);
            check(!rawJson.Contains(secret, StringComparison.Ordinal) &&
                  !rawJson.Contains("gem-key-12345678", StringComparison.Ordinal) &&
                  !rawJson.Contains("custom-key-87654321", StringComparison.Ordinal) &&
                  rawJson.Contains("dpapi:v1:", StringComparison.Ordinal),
                "translation-config.json contains zero plaintext API keys on disk");

            var reloaded = TranslationConfigStore.Load(cfgPath);
            check(TranslationConfigStore.DecryptApiKey(reloaded, TranslationProviderKind.OpenAI) == secret &&
                  TranslationConfigStore.DecryptApiKey(reloaded, TranslationProviderKind.Gemini) == "gem-key-12345678" &&
                  TranslationConfigStore.DecryptApiKey(reloaded, TranslationProviderKind.CustomOpenAi) == "custom-key-87654321",
                "reloaded translation-config.json decrypts all provider API keys via DPAPI");

            // Modifying model/URL with blank API key preserves existing encrypted key
            TranslationConfigStore.UpsertProfile(reloaded, TranslationProviderKind.CustomOpenAi, "https://proxy2.example.test/v1", "my-model-v3", "", cfgPath);
            var afterEdit = TranslationConfigStore.Load(cfgPath);
            check(afterEdit.GetProfile(TranslationProviderKind.CustomOpenAi)?.Model == "my-model-v3" &&
                  TranslationConfigStore.DecryptApiKey(afterEdit, TranslationProviderKind.CustomOpenAi) == "custom-key-87654321",
                "modifying custom provider model/URL with blank key preserves existing DPAPI key");

            // Delete profile removes config and deactivates if active
            afterEdit.ActiveProvider = nameof(TranslationProviderKind.CustomOpenAi);
            TranslationConfigStore.Save(afterEdit, cfgPath);
            TranslationConfigStore.DeleteProfile(afterEdit, TranslationProviderKind.CustomOpenAi, cfgPath);
            var afterDelete = TranslationConfigStore.Load(cfgPath);
            check(afterDelete.GetProfile(TranslationProviderKind.CustomOpenAi) is null &&
                  afterDelete.ActiveKind == TranslationProviderKind.None,
                "deleting active translation profile removes config and disables translation");

            // URL validation: allows HTTPS & loopback HTTP, rejects remote HTTP
            check(TranslationProviderCatalog.NormalizeChatCompletionsUrl("https://api.openai.com/v1") == "https://api.openai.com/v1/chat/completions" &&
                  TranslationProviderCatalog.NormalizeChatCompletionsUrl("https://api.openai.com/v1/chat/completions") == "https://api.openai.com/v1/chat/completions" &&
                  TranslationProviderCatalog.NormalizeChatCompletionsUrl("http://127.0.0.1:11434/v1") == "http://127.0.0.1:11434/v1/chat/completions",
                "chat completions URL normalization handles base URL, full path, and loopback HTTP");

            bool rejectedHttp = false;
            try { TranslationProviderCatalog.NormalizeChatCompletionsUrl("http://remote.insecure.example/v1"); }
            catch (ArgumentException) { rejectedHttp = true; }
            check(rejectedHttp, "translation API rejects insecure remote HTTP Base URL");

            // API key normalization & validation (strips BOM/zero-width/Bearer prefix, rejects non-ASCII/spaces/controls)
            check(TranslationProviderCatalog.NormalizeAndValidateApiKey("\uFEFF  Bearer  sk-abc\u200B123  ", allowEmpty: false) == "sk-abc123" &&
                  TranslationProviderCatalog.NormalizeAndValidateApiKey("BearerToken123", allowEmpty: false) == "BearerToken123" &&
                  TranslationProviderCatalog.NormalizeAndValidateApiKey(" \u200B\uFEFF ", allowEmpty: true) == "",
                "API key normalization strips invisible format chars and optional Bearer prefix without altering valid tokens");

            bool RejectsWithInvalidKey(string raw)
            {
                try
                {
                    TranslationProviderCatalog.NormalizeAndValidateApiKey(raw, allowEmpty: false);
                    return false;
                }
                catch (ArgumentException ex)
                {
                    return ex.Message == I18n.T("trans.err.invalid_key");
                }
            }

            bool emptyRejected = false;
            try { TranslationProviderCatalog.NormalizeAndValidateApiKey(" \u200B ", allowEmpty: false); }
            catch (ArgumentException ex) { emptyRejected = ex.Message == I18n.T("trans.err.missing_key"); }

            check(emptyRejected &&
                  RejectsWithInvalidKey("sk-abc 多余文字") &&
                  RejectsWithInvalidKey("密钥：sk-abc") &&
                  RejectsWithInvalidKey("sk-••••1234") &&
                  RejectsWithInvalidKey("sk-abc extra") &&
                  RejectsWithInvalidKey("sk-abc\nsecond"),
                "API key validation rejects empty, non-ASCII, masked bullet, embedded space, and newline inputs with dedicated error");

            string invalidKeyDesc = "";
            try { _ = new CloudTranslation(TranslationProviderKind.DeepSeek, "https://api.deepseek.com", "deepseek-flash", "sk-abc 多余文字", "zh-CN"); }
            catch (Exception ex) { invalidKeyDesc = CloudTranslation.DescribeError(ex, false, ""); }
            check(invalidKeyDesc == I18n.T("trans.err.invalid_key") &&
                  !invalidKeyDesc.Contains(I18n.T("trans.err.network"), StringComparison.Ordinal),
                "CloudTranslation reports invalid API key error directly instead of misreporting network failure");

            bool upsertRejectedInvalidKey = false;
            try { TranslationConfigStore.UpsertProfile(afterDelete, TranslationProviderKind.DeepSeek, "", "deepseek-flash", "sk-abc 多余文字", cfgPath); }
            catch (ArgumentException ex) { upsertRejectedInvalidKey = ex.Message == I18n.T("trans.err.invalid_key"); }
            TranslationConfigStore.UpsertProfile(afterDelete, TranslationProviderKind.DeepSeek, "", "deepseek-flash", "\uFEFFBearer sk-clean\u200B-999", cfgPath);
            var afterNormSave = TranslationConfigStore.Load(cfgPath);
            check(upsertRejectedInvalidKey &&
                  TranslationConfigStore.DecryptApiKey(afterNormSave, TranslationProviderKind.DeepSeek) == "sk-clean-999",
                "UpsertProfile rejects non-ASCII API keys and normalizes Bearer/zero-width characters before DPAPI encryption");

            // Test OpenAI, Gemini, and Custom OpenAI-compatible (including HTTP 400 response_format fallback & markdown fence stripping)
            int customCalls = 0;
            string lastUrl = "";
            string? lastAuth = null;
            var stub = new StubHttpHandler(req =>
            {
                lastUrl = req.RequestUri!.AbsoluteUri;
                lastAuth = req.Headers.Authorization?.ToString();
                string reqBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                if (req.RequestUri.Host == "custom.compat.test")
                {
                    customCalls++;
                    if (reqBody.Contains("response_format"))
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("unsupported response_format") };
                    string fenced = "```json\n{\"0\":\"Hello world\"}\n```";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = fenced } } } }))
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"0\":\"Bonjour le monde\"}" } } } }))
                };
            });
            using var http = new HttpClient(stub);

            var customSvc = new CloudTranslation(TranslationProviderKind.CustomOpenAi, "https://custom.compat.test/v1", "llama-3.1", "tok-abc", "en-US");
            string sampleOut = customSvc.TestConnectionAsync(default, http).GetAwaiter().GetResult();
            check(sampleOut == "Hello world" && customCalls == 2 && lastUrl == "https://custom.compat.test/v1/chat/completions" && lastAuth == "Bearer tok-abc",
                "custom OpenAI-compatible API supports test connection, 400 response_format retry, and markdown JSON fence stripping");

            // Chinese lyrics translated to French MUST NOT be skipped!
            var geminiSvc = new CloudTranslation(TranslationProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", "gem-key", "fr-FR");
            var zhLyrics = new[] { new LyricLine(1000, "你好世界", "") };
            var frResult = geminiSvc.TranslateAsync(zhLyrics, default, http).GetAwaiter().GetResult();
            check(frResult[0].Chinese == "Bonjour le monde" && lastUrl.Contains("generativelanguage.googleapis.com"),
                "Gemini endpoint translates Chinese original lyrics into non-Chinese target language (fr-FR)");

            // Provider defaults, fixed Content-Length, progressive 400 fallbacks (OpenAI max_completion_tokens, Qwen enable_thinking, Gemini reasoning_effort), and real error reporting
            check(TranslationProviderCatalog.Get(TranslationProviderKind.DeepSeek).DefaultModel == "deepseek-flash",
                "DeepSeek catalog defaults to current deepseek-flash model");

            int openAiCalls = 0, qwenCalls = 0, deepSeekCalls = 0;
            bool sawContentLength = false, geminiProSkippedNone = false;
            var compatStub = new StubHttpHandler(req =>
            {
                if (req.Content?.Headers.ContentLength is > 0) sawContentLength = true;
                string reqBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                string host = req.RequestUri!.Host;
                if (host == "api.openai.com")
                {
                    openAiCalls++;
                    if (reqBody.Contains("\"max_tokens\""))
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent("""{"error":{"message":"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead."}}""")
                        };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"0\":\"你好，世界\"}" } } } }))
                    };
                }
                if (host == "dashscope.aliyuncs.com")
                {
                    qwenCalls++;
                    if (reqBody.Contains("\"enable_thinking\""))
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent("""{"error":{"message":"enable_thinking is not supported for this model"}}""")
                        };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"0\":\"你好，世界\"}" } } } }))
                    };
                }
                if (host == "api.deepseek.com")
                {
                    deepSeekCalls++;
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent("""{"error":{"message":"Model Not Exist"}}""")
                    };
                }
                if (host == "generativelanguage.googleapis.com")
                {
                    geminiProSkippedNone = !reqBody.Contains("\"reasoning_effort\"");
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"0\":\"你好，世界\"}" } } } }))
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            });
            using var compatHttp = new HttpClient(compatStub);

            var openAi5 = new CloudTranslation(TranslationProviderKind.OpenAI, "https://api.openai.com/v1", "gpt-5-mini", "sk-test", "zh-CN");
            string oaiOut = openAi5.TestConnectionAsync(default, compatHttp).GetAwaiter().GetResult();
            var qwenSvc = new CloudTranslation(TranslationProviderKind.Qwen, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-turbo", "sk-qwen", "zh-CN");
            string qwenOut = qwenSvc.TestConnectionAsync(default, compatHttp).GetAwaiter().GetResult();
            var geminiPro = new CloudTranslation(TranslationProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-pro", "gem-key", "zh-CN");
            string gemProOut = geminiPro.TestConnectionAsync(default, compatHttp).GetAwaiter().GetResult();
            check(sawContentLength && oaiOut == "你好，世界" && openAiCalls == 2 &&
                  qwenOut == "你好，世界" && qwenCalls == 2 &&
                  gemProOut == "你好，世界" && geminiProSkippedNone,
                "CloudTranslation sends fixed Content-Length JSON, retries OpenAI max_completion_tokens and Qwen enable_thinking on HTTP 400, and avoids reasoning_effort=none on Gemini Pro");

            string deepSeekErrDesc = "";
            try
            {
                var dsSvc = new CloudTranslation(TranslationProviderKind.DeepSeek, "https://api.deepseek.com", "bad-model", "sk-ds", "zh-CN");
                dsSvc.TestConnectionAsync(default, compatHttp).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                deepSeekErrDesc = CloudTranslation.DescribeError(ex, false, "");
            }
            check(deepSeekCalls == 1 &&
                  deepSeekErrDesc.Contains("404", StringComparison.Ordinal) &&
                  deepSeekErrDesc.Contains("Model Not Exist", StringComparison.Ordinal) &&
                  !deepSeekErrDesc.Contains(I18n.T("trans.err.network"), StringComparison.Ordinal),
                "HTTP 404/400 API errors surface HTTP status and provider error.message instead of misreporting network failure");

            // Local LibreTranslate /languages check detects installed vs missing target model
            var ltStub = new StubHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == "/languages")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""[{"code":"en","name":"English"},{"code":"zh","name":"Chinese"}]""")
                    };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            using var ltHttp = new HttpClient(ltStub);
            var ltHasZh = Lyrics.TestLocalLibreTranslateAsync("http://127.0.0.1:5000", "zh-CN", default, ltHttp).GetAwaiter().GetResult();
            var ltNoJa = Lyrics.TestLocalLibreTranslateAsync("http://127.0.0.1:5000", "ja-JP", default, ltHttp).GetAwaiter().GetResult();
            check(ltHasZh.InstalledCount == 2 && ltHasZh.HasTargetLanguage && !ltNoJa.HasTargetLanguage,
                "local LibreTranslate probe verifies installed language models and detects missing target models");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void RunTranslationCacheAndBilingualExportChecks(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("DeskLattice.P19Cache.");
        try
        {
            int apiCalls = 0;
            var sentBatches = new List<string>();
            var stub = new StubHttpHandler(req =>
            {
                apiCalls++;
                string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                sentBatches.Add(body);
                using var doc = JsonDocument.Parse(body);
                string userJson = doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
                string sysPrompt = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
                string tag = sysPrompt.Contains("Japanese") ? "JA:" : "EN:";
                using var mapDoc = JsonDocument.Parse(userJson);
                var respMap = new Dictionary<string, string>();
                foreach (var prop in mapDoc.RootElement.EnumerateObject())
                    respMap[prop.Name] = tag + prop.Value.GetString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        choices = new[] { new { message = new { content = JsonSerializer.Serialize(respMap) } } }
                    }))
                };
            });
            using var http = new HttpClient(stub);

            var openAi = new CloudTranslation(TranslationProviderKind.OpenAI, "https://api.openai.com/v1", "gpt-4o-mini", "k1", "en-US");
            var deepSeek = new CloudTranslation(TranslationProviderKind.DeepSeek, "https://api.deepseek.com", "deepseek-chat", "k2", "en-US");

            LyricLine[] v1 =
            [
                new(1000, "夜に駆ける", ""),
                new(4000, "沈むように溶けてゆくように", "")
            ];

            // 1. First play -> calls API once and writes permanent cache
            var run1 = TranslationCache.TranslateWithCacheAsync("夜に駆ける", "YOASOBI", v1, "en-US",
                TranslationProviderKind.OpenAI, openAi, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(apiCalls == 1 && run1.CalledApi && run1.Lines[0].Chinese == "EN:夜に駆ける" && run1.Lines[1].Chinese == "EN:沈むように溶けてゆくように",
                "first play calls translation API and permanently caches translated lines");

            // 2. Second play with DIFFERENT model/provider -> reuses local cache with ZERO API calls!
            var run2 = TranslationCache.TranslateWithCacheAsync("夜に駆ける", "YOASOBI", v1, "en-US",
                TranslationProviderKind.DeepSeek, deepSeek, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(apiCalls == 1 && run2.UsedCache && !run2.CalledApi && run2.Lines[0].Chinese == "EN:夜に駆ける",
                "second play & provider switch reuse permanent local translation cache with zero API calls");

            // 3. Lyrics changed (1 unchanged + 1 edited + 1 added) -> ONLY diff lines sent to API!
            LyricLine[] v2 =
            [
                new(1000, "夜に駆ける", ""),
                new(4000, "二人だけの空が広がる夜に", ""),
                new(7000, "さよならだけだった", "")
            ];
            var run3 = TranslationCache.TranslateWithCacheAsync("夜に駆ける", "YOASOBI", v2, "en-US",
                TranslationProviderKind.DeepSeek, deepSeek, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(apiCalls == 2 && run3.CalledApi && run3.TranslatedLineCount == 2 &&
                  !sentBatches[^1].Contains("夜に駆ける") &&
                  run3.Lines[0].Chinese == "EN:夜に駆ける" &&
                  run3.Lines[2].Chinese == "EN:さよならだけだった",
                "lyric edits trigger diff-only translation sending only added/changed lines");

            // 4. Multi-language isolation: translating same track to zh-CN doesn't collide with en-US cache
            var runZh = TranslationCache.TranslateWithCacheAsync("夜に駆ける", "YOASOBI", v1, "zh-CN",
                TranslationProviderKind.DeepSeek, deepSeek, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            var summary = TranslationCache.GetSummary(dir.FullName);
            check(summary.SongCount == 1 && summary.EntryCount == 2 && summary.TotalBytes > 0 && runZh.CalledApi,
                "multi-language cache isolates en-US and zh-CN per track and reports accurate song/entry stats");

            // 5. Existing bilingual Chinese lyrics for zh-CN target waste ZERO API calls
            int beforeExisting = apiCalls;
            LyricLine[] alreadyBilingual = [new(1000, "Hello world", "你好世界")];
            var runSkip = TranslationCache.TranslateWithCacheAsync("Existing", "Artist", alreadyBilingual, "zh-CN",
                TranslationProviderKind.OpenAI, openAi, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(apiCalls == beforeExisting && !runSkip.CalledApi && runSkip.Lines[0].Chinese == "你好世界",
                "existing bilingual target-language lyrics skip API translation completely");

            // 6. Force retranslate bypasses cache & updates saved translation
            int beforeForce = apiCalls;
            var runForce = TranslationCache.TranslateWithCacheAsync("夜に駆ける", "YOASOBI", v1, "en-US",
                TranslationProviderKind.DeepSeek, deepSeek, null, default, forceRetranslate: true, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(apiCalls == beforeForce + 1 && runForce.CalledApi,
                "manual retranslate bypasses cache and updates stored translation");

            // 7. Export bilingual LRC round-trip
            string exportPath = Path.Combine(dir.FullName, "YOASOBI - 夜に駆ける.lrc");
            Lyrics.ExportBilingualLrc(exportPath, run3.Lines, "夜に駆ける", "YOASOBI");
            var parsedBack = Lyrics.Parse(File.ReadAllText(exportPath, Encoding.UTF8));
            check(parsedBack.Length == 3 && parsedBack[0].Text == "夜に駆ける" && parsedBack[0].Chinese == "EN:夜に駆ける",
                "exported bilingual LRC preserves timestamps, originals, and translations cleanly");

            // 8. Delete single track target & ClearAll
            int delOne = TranslationCache.DeleteTrack("夜に駆ける", "YOASOBI", "en-US", dir.FullName);
            var afterDelOne = TranslationCache.GetSummary(dir.FullName);
            int cleared = TranslationCache.ClearAll(dir.FullName);
            var afterClear = TranslationCache.GetSummary(dir.FullName);
            check(delOne == 1 && afterDelOne.EntryCount == 1 && cleared == 1 && afterClear.EntryCount == 0,
                "per-track cache deletion and clear-all cache management work accurately");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void RunInternationalLyricsAndSmartPriorityChecks(Action<bool, string> check)
    {
        var baseSnap = MediaSnapshot.Empty with
        {
            HasSession = true,
            SourceAppId = "AppleMusic.exe",
            SourceDisplayName = "Apple Music",
            PlaybackState = MediaPlaybackState.Playing,
            EndTime = TimeSpan.FromSeconds(240)
        };

        // Dedicated international music players supported (browsers still excluded!)
        check(OnlineLyrics.IsSupportedPlayer(baseSnap) &&
              OnlineLyrics.IsSupportedPlayer(baseSnap with { SourceAppId = "TIDAL.exe", SourceDisplayName = "TIDAL" }) &&
              OnlineLyrics.IsSupportedPlayer(baseSnap with { SourceAppId = "MusicBee.exe", SourceDisplayName = "MusicBee" }) &&
              !OnlineLyrics.IsSupportedPlayer(baseSnap with { SourceAppId = "chrome.exe", SourceDisplayName = "Google Chrome" }),
            "international music players (Apple Music, TIDAL, MusicBee) supported while browsers stay excluded");

        // Only supported lyrics sources are listed in catalog (no disabled placeholder entries)
        check(LyricsSourceCatalog.Configurable.All(s => s.IsAvailable) &&
              !LyricsSourceCatalog.Configurable.Any(s => s.Id.Contains("spotify", StringComparison.OrdinalIgnoreCase) || s.Id.Contains("apple", StringComparison.OrdinalIgnoreCase)),
            "lyrics source catalog lists only genuinely supported sources");

        // Song language detection
        var zhSong = baseSnap with { Title = "稻香", Artist = "周杰伦" };
        var jaSong = baseSnap with { Title = "夜に駆ける", Artist = "YOASOBI" };
        var koSong = baseSnap with { Title = "밤양갱", Artist = "비비" };
        var enSong = baseSnap with { Title = "Blinding Lights", Artist = "The Weeknd" };
        check(OnlineLyrics.DetectTrackLanguageHint(zhSong) == TrackLanguageHint.Chinese &&
              OnlineLyrics.DetectTrackLanguageHint(jaSong) == TrackLanguageHint.Japanese &&
              OnlineLyrics.DetectTrackLanguageHint(koSong) == TrackLanguageHint.Korean &&
              OnlineLyrics.DetectTrackLanguageHint(enSong) == TrackLanguageHint.Foreign,
            "song language detector distinguishes Chinese, Japanese, Korean, and foreign tracks");

        // Smart priority: English UI + Japanese song -> overseas first; Chinese UI + Chinese song -> domestic first; manual ALWAYS wins!
        var enOpts = new LyricSearchOptions(UseLrclib: true, UseDomesticSources: true, UseQq: true, UseKugou: true,
            UseMusixmatch: true, MusixmatchApiKey: "mm-key", AutoOrder: true, UiLanguageOverride: "en-US", TargetTranslationLang: "en-US");
        var jaOrderInEn = OnlineLyrics.ResolveSourceOrder(jaSong, enOpts);
        check(jaOrderInEn[0] == LyricsSourceCatalog.Lrclib && jaOrderInEn[1] == LyricsSourceCatalog.Musixmatch,
            "English UI playing Japanese song prioritizes overseas sources (LRCLIB, Musixmatch) over domestic");

        var zhOpts = enOpts with { UiLanguageOverride = "zh-CN", TargetTranslationLang = "zh-CN" };
        var zhOrderInZh = OnlineLyrics.ResolveSourceOrder(zhSong, zhOpts);
        check(zhOrderInZh[0] == LyricsSourceCatalog.NetEase && zhOrderInZh[1] == LyricsSourceCatalog.Qq,
            "Chinese UI playing Chinese song prioritizes domestic sources (NetEase, QQ, Kugou)");

        var manualOpts = enOpts with
        {
            AutoOrder = false,
            SourceOrder = [LyricsSourceCatalog.Musixmatch, LyricsSourceCatalog.Qq, LyricsSourceCatalog.Lrclib]
        };
        var manualOrder = OnlineLyrics.ResolveSourceOrder(zhSong, manualOpts);
        check(manualOrder[0] == LyricsSourceCatalog.Musixmatch && manualOrder[1] == LyricsSourceCatalog.Qq,
            "user manual source order always overrides smart auto-order");

        // End-to-end international flow: UK English user playing Japanese song on Apple Music ->
        // Matches Musixmatch / LRCLIB overseas lyrics (no Chinese tlyric enrichment!) -> translates to English & caches permanently!
        var dir = Directory.CreateTempSubdirectory("DeskLattice.P19Intl.");
        try
        {
            var requestedHosts = new List<string>();
            var intlStub = new StubHttpHandler(req =>
            {
                requestedHosts.Add(req.RequestUri!.Host);
                if (req.RequestUri.Host == "lrclib.net")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
                if (req.RequestUri.Host == "api.musixmatch.com")
                {
                    if (req.RequestUri.AbsolutePath.Contains("matcher.subtitle.get"))
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("""
                            {"message":{"header":{"status_code":200},"body":{"subtitle":{"subtitle_body":"[00:05.00]沈むように溶けてゆくように\n[00:10.00]二人だけの空が広がる夜に","subtitle_length":240}}}}
                            """)
                        };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        {"message":{"header":{"status_code":200},"body":{"track_list":[{"track":{"track_id":991,"track_name":"夜に駆ける","artist_name":"YOASOBI","album_name":"THE BOOK","track_length":240,"has_subtitles":1}}]}}}
                        """)
                    };
                }
                if (req.RequestUri.Host == "api.openai.com")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new
                        {
                            choices = new[] { new { message = new { content = """{"0":"As if sinking, as if melting away","1":"Into a night sky for just the two of us"}""" } } }
                        }))
                    };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            });
            using var http = new HttpClient(intlStub);

            var match = OnlineLyrics.SearchAsync(jaSong, default, enOpts with { CacheDir = null, WriteCache = false }, http).GetAwaiter().GetResult();
            check(match.HasLyrics && match.Source == "Musixmatch" && !match.HasChinese &&
                  requestedHosts[0] == "lrclib.net" && requestedHosts.Contains("api.musixmatch.com") &&
                  !requestedHosts.Contains("music.163.com"),
                "international English user falls back from LRCLIB to Musixmatch overseas lyrics without touching NetEase Chinese enrichment");

            var openAi = new CloudTranslation(TranslationProviderKind.OpenAI, "https://api.openai.com/v1", "gpt-4o-mini", "sk-uk-test", "en-US");
            var trans1 = TranslationCache.TranslateWithCacheAsync(jaSong.Title, jaSong.Artist, match.Lines, "en-US",
                TranslationProviderKind.OpenAI, openAi, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            int hostCountAfterFirst = requestedHosts.Count;
            var trans2 = TranslationCache.TranslateWithCacheAsync(jaSong.Title, jaSong.Artist, match.Lines, "en-US",
                TranslationProviderKind.OpenAI, openAi, null, default, cacheDir: dir.FullName, transport: http).GetAwaiter().GetResult();
            check(trans1.Lines[0].Chinese == "As if sinking, as if melting away" &&
                  trans2.UsedCache && !trans2.CalledApi && requestedHosts.Count == hostCountAfterFirst,
                "end-to-end UK English UI + Japanese track translates overseas lyrics to English and serves permanent cache offline");

            // Manual candidate search returns structured results from enabled sources
            var cands = OnlineLyrics.SearchCandidatesAsync("夜に駆ける", "YOASOBI", 240, enOpts, default, http).GetAwaiter().GetResult();
            check(cands.Any(c => c.SourceKey == LyricsSourceCatalog.Musixmatch && c.TrackTitle == "夜に駆ける"),
                "manual candidate search aggregates structured results across enabled sources");

            // NetEase word-by-word YRC parser
            var yrc = Lyrics.ParseNetEaseYrc("[1200,3000](1200,500,0)Hel(1700,500,0)lo (2200,800,0)world\n[5000,2000](5000,1000,0)Line two");
            check(yrc.Length == 2 && yrc[0].Ms == 1200 && yrc[0].Text == "Hello world" && yrc[1].Text == "Line two",
                "NetEase word-by-word YRC parser extracts clean timestamped lyric lines");

            // LyricsSourceSettings DPAPI Musixmatch key persistence
            string srcPath = Path.Combine(dir.FullName, "lyrics-sources.json");
            var srcCfg = LyricsSourceCatalog.Load(srcPath);
            LyricsSourceCatalog.SaveMusixmatchApiKey(srcCfg, "mm-secret-key-999", srcPath);
            string rawSrcJson = File.ReadAllText(srcPath, Encoding.UTF8);
            var reloadedSrc = LyricsSourceCatalog.Load(srcPath);
            check(!rawSrcJson.Contains("mm-secret-key-999", StringComparison.Ordinal) &&
                  LyricsSourceCatalog.DecryptMusixmatchApiKey(reloadedSrc) == "mm-secret-key-999",
                "Musixmatch API key persists encrypted via DPAPI with zero plaintext on disk");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void RunLongTextUiChecks(Action<bool, string> check)
    {
        DeskFlow.App wpfApp;
        if (System.Windows.Application.Current is DeskFlow.App existing)
        {
            wpfApp = existing;
        }
        else
        {
            wpfApp = new DeskFlow.App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            wpfApp.InitializeComponent();
        }
        var layoutField = typeof(DeskFlow.App).GetField("layout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        if (layoutField.GetValue(wpfApp) is null)
        {
            var doc = new LayoutDocument();
            RuleEngine.EnsureFences(doc);
            layoutField.SetValue(wpfApp, doc);
        }
        SurfaceKit.SyncMenuResources();
        check(wpfApp.Resources[typeof(ComboBox)] is System.Windows.Style &&
              wpfApp.Resources[typeof(ComboBoxItem)] is System.Windows.Style &&
              wpfApp.Resources[typeof(CheckBox)] is System.Windows.Style &&
              wpfApp.Resources["SoftButton"] is System.Windows.Style &&
              wpfApp.Resources["SoftInput"] is System.Windows.Style &&
              wpfApp.Resources["SoftPasswordBox"] is System.Windows.Style &&
              wpfApp.Resources["MenuPrimaryBg"] is System.Windows.Media.SolidColorBrush,
            "App.xaml defines unified dark/light ComboBox, CheckBox, SoftButton, SoftInput, SoftPasswordBox, and MenuPrimaryBg resources");

        // Verify SettingsWindow full-row click guard prevents double-triggering on embedded controls
        {
            var rowBorder = new System.Windows.Controls.Border();
            var rowDock = new System.Windows.Controls.DockPanel();
            var innerBtn = new System.Windows.Controls.Button { Content = "Refresh" };
            var innerCombo = new System.Windows.Controls.ComboBox();
            var innerCheck = new System.Windows.Controls.CheckBox();
            var innerLabel = new System.Windows.Controls.TextBlock { Text = "Label" };
            rowDock.Children.Add(innerBtn);
            rowDock.Children.Add(innerCombo);
            rowDock.Children.Add(innerCheck);
            rowDock.Children.Add(innerLabel);
            rowBorder.Child = rowDock;
            check(!SettingsWindow.ShouldTriggerRowClick(innerBtn, rowBorder) &&
                  !SettingsWindow.ShouldTriggerRowClick(innerCombo, rowBorder) &&
                  !SettingsWindow.ShouldTriggerRowClick(innerCheck, rowBorder) &&
                  SettingsWindow.ShouldTriggerRowClick(innerLabel, rowBorder) &&
                  SettingsWindow.ShouldTriggerRowClick(rowBorder, rowBorder),
                "SettingsWindow full-row click guard blocks embedded Button/ComboBox/CheckBox while allowing row and label clicks");
        }

        // Verify ClockWeatherWidget Loading -> Ready preserves city/pill height without layout jump
        {
            var cw = new ClockWeatherWidget();
            cw.RenderWeather(null, hasCity: true, cityName: "北京", autoLocate: false, state: WeatherStateKind.Loading);
            bool loadingStable = cw.IsCityVisible && cw.DisplayedCityText == "北京" &&
                                 cw.DisplayedWeatherText == "--°C" && cw.WeatherPillElement.MinHeight >= 28;
            cw.RenderWeather(new WeatherSnapshot { CityName = "北京", TemperatureC = 22, WeatherCode = 0, IsDay = true, FetchedAtUtc = DateTime.UtcNow },
                hasCity: true, cityName: "北京", autoLocate: false, state: WeatherStateKind.Ready);
            bool readyStable = cw.IsCityVisible && cw.DisplayedCityText == "北京" && cw.WeatherPillElement.MinHeight >= 28;
            check(loadingStable && readyStable,
                "ClockWeatherWidget preserves city slot and minimum pill height across Loading -> Ready");
        }

        foreach (string locale in new[] { "zh-CN", "en-US", "de-DE", "ru-RU", "ja-JP" })
        {
            I18n.SetLanguage(locale, notify: false);
            string date = ClockWeatherWidget.FormatDateLine(new DateTime(2026, 12, 30), true, true);
            string weather = WeatherService.DescribeWmo(95);
            using var player = new MediaPlayerWidget(startTimer: false);
            var sampleSnap = MediaSnapshot.Empty with
            {
                HasSession = true,
                SourceAppId = "Spotify.exe",
                SourceDisplayName = "Spotify",
                Title = "Sample Song",
                Artist = "Demo Artist",
                PlaybackState = MediaPlaybackState.Playing,
                EndTime = TimeSpan.FromSeconds(180)
            };
            player.RenderSnapshot(sampleSnap);
            var artistHostField = typeof(MediaPlayerWidget).GetField("artistClipHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var titleHostField = typeof(MediaPlayerWidget).GetField("titleClipHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var artistHost = (System.Windows.FrameworkElement)artistHostField.GetValue(player)!;
            var titleHost = (System.Windows.FrameworkElement)titleHostField.GetValue(player)!;
            player.RenderSnapshot(sampleSnap with { Artist = "", AlbumTitle = "" });
            bool noArtistJump = artistHost.Visibility == System.Windows.Visibility.Visible &&
                                titleHost.Height >= 24 && artistHost.Height >= 18;
            player.RenderSnapshot(sampleSnap);

            var menu = player.BuildContextMenuForTest();
            var lyricsMenu = menu.Items.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Header, I18n.T("lyrics.menu")));
            var topItems = lyricsMenu?.Items.OfType<MenuItem>().ToArray() ?? [];
            var srcSub = topItems.FirstOrDefault(i => Equals(i.Header, I18n.T("lyrics.sources_group")));
            var transSub = topItems.FirstOrDefault(i => Equals(i.Header, I18n.T("lyrics.translation_group")));
            var timingSub = topItems.FirstOrDefault(i => Equals(i.Header, I18n.T("lyrics.timing_group")));
            var manageSub = topItems.FirstOrDefault(i => Equals(i.Header, I18n.T("lyrics.manage_group")));
            check(noArtistJump && !string.IsNullOrWhiteSpace(date) && !string.IsNullOrWhiteSpace(weather) &&
                  lyricsMenu is not null && topItems.Length == 8 &&
                  srcSub is not null && transSub is not null && timingSub is not null && manageSub is not null &&
                  srcSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.sources_manager"))) &&
                  transSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("trans.menu"))) &&
                  transSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.trans_cache_mgr"))) &&
                  !transSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.clear_song_trans"))) &&
                  !manageSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.export_bilingual"))) &&
                  timingSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.strict_sync"))),
                $"locale {locale} keeps fixed media header slots and renders compact 8-item lyrics menu");

            // When current track has bilingual lyrics, Clear Translation and Export Bilingual LRC appear cleanly
            typeof(MediaPlayerWidget).GetField("lyrics", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(player, new[] { new LyricLine(1000, "Hello", "你好") });
            var menuWithTrans = player.BuildContextMenuForTest();
            var lyricsWithTrans = menuWithTrans.Items.OfType<MenuItem>().First(i => Equals(i.Header, I18n.T("lyrics.menu")));
            var transSub2 = lyricsWithTrans.Items.OfType<MenuItem>().First(i => Equals(i.Header, I18n.T("lyrics.translation_group")));
            var manageSub2 = lyricsWithTrans.Items.OfType<MenuItem>().First(i => Equals(i.Header, I18n.T("lyrics.manage_group")));
            check(transSub2.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.clear_song_trans"))) &&
                  manageSub2.Items.OfType<MenuItem>().Any(i => Equals(i.Header, I18n.T("lyrics.export_bilingual"))),
                $"locale {locale} shows Clear Translation and Export Bilingual LRC when current track has translations");

            // Verify TrayMenu, SettingsWindow (all 6 pages), glass confirm dialogs, and editor dialogs fit cleanly
            var traySpecs = TrayHost.BuildTrayMenuSpecs(wpfApp, _ => { });
            var settingsWin = new SettingsWindow(wpfApp);
            for (int page = 0; page < 6; page++)
            {
                settingsWin.SelectPage(page);
                settingsWin.Measure(new System.Windows.Size(708, 528));
            }
            var transDlg = new TranslationConfigWindow();
            transDlg.Measure(new System.Windows.Size(600, 800));
            var cacheDlg = new TranslationCacheWindow();
            cacheDlg.Measure(new System.Windows.Size(600, 800));
            var mgrDlg = new LyricsManagerWindow(sampleSnap, "LRCLIB");
            mgrDlg.Measure(new System.Windows.Size(600, 800));
            var dangerConfirm = SurfaceKit.CreateConfirmDialog(
                null,
                I18n.F("audit.confirm_body", 3, "C:\\Desktop\\a.lnk\nC:\\Desktop\\b.lnk"),
                I18n.T("audit.confirm_title"),
                confirmLabel: I18n.T("audit.recycle"),
                isDanger: true);
            dangerConfirm.Measure(new System.Windows.Size(600, 800));
            var privacyConfirm = SurfaceKit.CreateConfirmDialog(
                null,
                I18n.F("trans.dialog.privacy_prompt", "DeepSeek"),
                I18n.T("trans.dialog.privacy_title"),
                confirmLabel: I18n.T("trans.dialog.save_enable"),
                isDanger: false);
            privacyConfirm.Measure(new System.Windows.Size(600, 800));

            check(traySpecs.Count > 0 && settingsWin.Width <= 708 &&
                  transDlg.DesiredSize.Width <= 560 && cacheDlg.DesiredSize.Width <= 560 &&
                  mgrDlg.DesiredSize.Width <= 580 &&
                  dangerConfirm.DesiredSize.Width <= 440 && dangerConfirm.IsDanger &&
                  !dangerConfirm.ConfirmButton.IsDefault && dangerConfirm.CancelButton?.IsCancel == true &&
                  !privacyConfirm.ConfirmButton.IsDefault && privacyConfirm.CancelButton?.IsCancel == true,
                $"locale {locale} tray, 6-page SettingsWindow, dialogs, and non-default danger/privacy confirm dialogs fit cleanly");
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }
}