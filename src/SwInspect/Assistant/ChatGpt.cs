using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwInspect.Assistant
{
    // ChatGPT inside the app, on the user's own ChatGPT plan: "Sign in with ChatGPT" for locally hosted apps
    // (OAuth with PKCE in the system browser, loopback callback, dynamic client registration; no API key and no
    // password ever reaches this app), then a Responses API loop that can call the SolidWorks tools.
    // https://developers.openai.com/siwc/token-sharing-open-source
    sealed class ChatGpt : ChatSession
    {
        const string Authorize = "https://auth.openai.com/api/accounts/authorize";
        const string TokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
        const string Issuer = "https://auth.openai.com";
        const string Resource = "https://api.openai.com/v1";
        const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
        const string AppName = "SwAssistant";
        public const string RecommendedModel = "gpt-6-astra";

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };

        readonly Tools tools;
        string accessToken;
        DateTime accessExpires = DateTime.MinValue;
        readonly SemaphoreSlim refreshLock = new SemaphoreSlim(1, 1);

        // The conversation as Responses input items (store=false, so we keep it); the base class keeps what the UI shows.
        readonly List<JObject> history = new List<JObject>();
        CancellationTokenSource stop;
        string signInError;
        bool signingIn;

        static ChatGpt()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public ChatGpt(Hub hub, Tools tools) : base(hub)
        {
            this.tools = tools;
        }

        public override string Name => "chatgpt";

        AiSettings.ChatGptAccount Account => hub.Ai.ChatGpt;

        // --- Sign in -------------------------------------------------------------------------------------

        public object StartSignIn(int serverPort)
        {
            lock (gate)
            {
                if (signingIn) return new { started = true, message = "Already waiting for the browser sign-in." };
                signingIn = true;
                signInError = null;
            }
            var listener = OpenCallbackListener(out int port);
            string redirect = $"http://127.0.0.1:{port}/auth/callback";
            string state = Random(24), nonce = Random(24), verifier = Random(48);
            string challenge = B64Url(SHA256.Create().ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var acct = Account;
            if (string.IsNullOrEmpty(hub.Ai.HostId))
            {
                hub.Ai.HostId = "urn:uuid:" + Guid.NewGuid().ToString("D");
                hub.Ai.Save();
            }
            bool returning = acct?.ClientId != null;
            var q = new List<(string, string)>
            {
                ("client_id", returning ? acct.ClientId : "dynamic_agent_client"),
                ("ext_agent_host_id", hub.Ai.HostId),
                ("response_type", "code"),
                ("redirect_uri", redirect),
                ("scope", Scopes),
                ("resource", Resource),
                ("state", state),
                ("nonce", nonce),
                ("code_challenge_method", "S256"),
                ("code_challenge", challenge),
            };
            if (!returning) q.Add(("agent_name_hint", AppName));
            if (returning && acct.Email != null) q.Add(("login_hint", acct.Email));
            if (returning && acct.IdToken != null) q.Add(("id_token_hint", Unprotect(acct.IdToken)));
            string url = Authorize + "?" + string.Join("&", q.Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}"));

            Task.Run(async () =>
            {
                try
                {
                    var cb = await WaitForCallback(listener, serverPort);
                    if (cb.TryGetValue("state", out var st) ? st != state : true)
                        throw new InvalidOperationException("The sign-in reply didn't match this attempt (state). Try again.");
                    if (cb.TryGetValue("error", out var err))
                        throw new InvalidOperationException(err == "access_denied" ? "Sign-in was cancelled, or ChatGPT plan use wasn't allowed." : $"ChatGPT sign-in failed: {err}.");
                    string clientId = returning ? acct.ClientId : (cb.TryGetValue("client_id", out var cid) ? cid : null);
                    if (!returning && (clientId == null || clientId == "dynamic_agent_client"))
                        throw new InvalidOperationException("ChatGPT didn't register this app (no client id came back). Try again.");
                    if (returning && cb.TryGetValue("client_id", out var cid2) && cid2 != acct.ClientId)
                        throw new InvalidOperationException("ChatGPT answered for a different registration; sign-in rejected.");
                    var tokens = await PostForm(TokenUrl, new Dictionary<string, string>
                    {
                        ["grant_type"] = "authorization_code",
                        ["client_id"] = clientId,
                        ["code"] = cb["code"],
                        ["code_verifier"] = verifier,
                        ["redirect_uri"] = redirect,
                        ["resource"] = Resource,
                    });
                    string idToken = (string)tokens["id_token"];
                    var claims = await ValidateIdToken(idToken, clientId, nonce);
                    var granted = ((string)tokens["scope"] ?? "").Split(' ');
                    if (!granted.Contains("chatgpt.tokens.use.direct"))
                        throw new InvalidOperationException("Signed in, but ChatGPT plan use wasn't granted to SwAssistant. Sign in again and allow it.");
                    if (returning && acct.Subject != null && (string)claims["sub"] != acct.Subject)
                        throw new InvalidOperationException("That's a different ChatGPT account from the one saved; sign out first to switch accounts.");
                    var a = new AiSettings.ChatGptAccount
                    {
                        ClientId = clientId,
                        Subject = (string)claims["sub"],
                        Email = (string)claims["email"],
                        Name = (string)claims["name"] ?? (string)claims["email"],
                        Model = acct?.Model,
                        RefreshToken = Protect((string)tokens["refresh_token"]),
                        IdToken = Protect(idToken),
                    };
                    accessToken = (string)tokens["access_token"];
                    accessExpires = DateTime.UtcNow.AddSeconds(((int?)tokens["expires_in"] ?? 3600) - 120);
                    hub.Ai.ChatGpt = a;
                    hub.Ai.Route = "chatgpt";
                    if (a.Model == null) a.Model = await PickModel();
                    hub.Ai.Save();
                    hub.Events.Add("ai", new { source = "chatgpt", message = $"Signed in to ChatGPT as {a.Name}", model = a.Model });
                }
                catch (Exception ex)
                {
                    lock (gate) signInError = Hub.Inner(ex).Message;
                    hub.Events.Add("ai", new { source = "chatgpt", error = signInError });
                }
                finally
                {
                    lock (gate) signingIn = false;
                    try { listener.Stop(); } catch { }
                }
            });
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return new { started = true, message = "Finish signing in in the browser window that opened." };
        }

        public void SignOut()
        {
            var a = Account;
            if (a?.RefreshToken != null)
            {
                try
                {
                    var cfg = JObject.Parse(Http.GetStringAsync(Issuer + "/.well-known/openid-configuration").Result);
                    var r = Http.PostAsync((string)cfg["revocation_endpoint"], new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = Unprotect(a.RefreshToken), ["token_type_hint"] = "refresh_token", ["client_id"] = a.ClientId,
                    })).Result;
                }
                catch { }
            }
            // The registration (client id) and host id are kept for the next sign-in; tokens go.
            if (a != null) { a.RefreshToken = null; a.IdToken = null; }
            accessToken = null;
            if (hub.Ai.Route == "chatgpt") hub.Ai.Route = null;
            hub.Ai.Save();
            hub.Events.Add("ai", new { source = "chatgpt", message = "Signed out of ChatGPT" });
        }

        static TcpListener OpenCallbackListener(out int port)
        {
            foreach (int p in new[] { 1455, 0 })
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, p);
                    l.Start();
                    port = ((IPEndPoint)l.LocalEndpoint).Port;
                    return l;
                }
                catch (SocketException) { }
            }
            throw new InvalidOperationException("Couldn't open a local port for the sign-in reply.");
        }

        // One request on the loopback port: the browser coming back from auth.openai.com.
        static async Task<Dictionary<string, string>> WaitForCallback(TcpListener listener, int serverPort)
        {
            var timeout = Task.Delay(TimeSpan.FromMinutes(10));
            while (true)
            {
                var accept = listener.AcceptTcpClientAsync();
                if (await Task.WhenAny(accept, timeout) == timeout)
                    throw new InvalidOperationException("Sign-in timed out. Try again.");
                using (var client = accept.Result)
                using (var stream = client.GetStream())
                {
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    string first = await reader.ReadLineAsync();
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                    var target = first?.Split(' ').ElementAtOrDefault(1) ?? "";
                    if (!target.StartsWith("/auth/callback"))
                    {
                        Respond(stream, 404, "Not found");
                        continue;
                    }
                    var query = target.Contains("?") ? target.Substring(target.IndexOf('?') + 1) : "";
                    var result = query.Split('&').Where(x => x.Length > 0).Select(x => x.Split(new[] { '=' }, 2))
                        .ToDictionary(x => Uri.UnescapeDataString(x[0]), x => x.Length == 2 ? Uri.UnescapeDataString(x[1].Replace('+', ' ')) : "");
                    bool ok = result.ContainsKey("code");
                    Respond(stream, 200,
                        $"<!doctype html><meta charset=utf-8><title>SwAssistant</title><body style=\"font-family:Segoe UI,sans-serif;background:#0e1014;color:#e7eaf0;display:grid;place-content:center;height:100vh;margin:0;text-align:center\">" +
                        (ok ? "<h2>Signed in to ChatGPT</h2><p>You can close this tab and go back to SwAssistant.</p>" : "<h2>Sign-in didn't finish</h2><p>Go back to SwAssistant and try again.</p>") +
                        $"<p><a style=\"color:#4f8cff\" href=\"http://localhost:{serverPort}/\">Open SwAssistant</a></p></body>");
                    return result;
                }
            }
        }

        static void Respond(NetworkStream stream, int status, string html)
        {
            var body = Encoding.UTF8.GetBytes(html);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
        }

        // Signature (JWKS, RS256), issuer, audience, expiry and nonce.
        static async Task<JObject> ValidateIdToken(string jwt, string clientId, string nonce)
        {
            var parts = (jwt ?? "").Split('.');
            if (parts.Length != 3) throw new InvalidOperationException("ChatGPT sent no valid ID token.");
            var header = JObject.Parse(Encoding.UTF8.GetString(FromB64Url(parts[0])));
            var claims = JObject.Parse(Encoding.UTF8.GetString(FromB64Url(parts[1])));
            if ((string)header["alg"] != "RS256") throw new InvalidOperationException($"Unexpected ID token algorithm {(string)header["alg"]}.");
            var cfg = JObject.Parse(await Http.GetStringAsync(Issuer + "/.well-known/openid-configuration"));
            var jwks = JObject.Parse(await Http.GetStringAsync((string)cfg["jwks_uri"]));
            var key = ((JArray)jwks["keys"]).FirstOrDefault(k => (string)k["kid"] == (string)header["kid"])
                ?? throw new InvalidOperationException("ID token signed with an unknown key.");
            using (var rsa = new RSACng())
            {
                rsa.ImportParameters(new RSAParameters { Modulus = FromB64Url((string)key["n"]), Exponent = FromB64Url((string)key["e"]) });
                if (!rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromB64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    throw new InvalidOperationException("ID token signature is invalid.");
            }
            if ((string)claims["iss"] != Issuer) throw new InvalidOperationException("ID token from the wrong issuer.");
            var aud = claims["aud"];
            bool audOk = aud is JArray arr ? arr.Any(x => (string)x == clientId) : (string)aud == clientId;
            if (!audOk) throw new InvalidOperationException("ID token is for a different app.");
            if (DateTimeOffset.FromUnixTimeSeconds((long)claims["exp"]) < DateTimeOffset.UtcNow.AddMinutes(-2)) throw new InvalidOperationException("ID token has expired.");
            if ((string)claims["nonce"] != nonce) throw new InvalidOperationException("ID token doesn't match this sign-in (nonce).");
            return claims;
        }

        async Task<string> AccessToken()
        {
            if (accessToken != null && DateTime.UtcNow < accessExpires) return accessToken;
            await refreshLock.WaitAsync();
            try
            {
                if (accessToken != null && DateTime.UtcNow < accessExpires) return accessToken;
                var a = Account;
                if (a?.RefreshToken == null) throw new InvalidOperationException("Not signed in to ChatGPT.");
                JObject t;
                try
                {
                    t = await PostForm(TokenUrl, new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token", ["client_id"] = a.ClientId, ["refresh_token"] = Unprotect(a.RefreshToken), ["resource"] = Resource,
                    });
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("ChatGPT sign-in has expired; sign in again. (" + Hub.Inner(ex).Message + ")");
                }
                accessToken = (string)t["access_token"];
                accessExpires = DateTime.UtcNow.AddSeconds(((int?)t["expires_in"] ?? 3600) - 120);
                if (t["refresh_token"] != null) a.RefreshToken = Protect((string)t["refresh_token"]);   // rotates
                hub.Ai.Save();
                return accessToken;
            }
            finally { refreshLock.Release(); }
        }

        // Models this account can use; the recommended one if it's there.
        public async Task<List<string>> Models()
        {
            var req = new HttpRequestMessage(HttpMethod.Get, Resource + "/models");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await AccessToken());
            var res = await Http.SendAsync(req);
            var json = JObject.Parse(await res.Content.ReadAsStringAsync());
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException((string)json["error"]?["message"] ?? $"Model list failed ({(int)res.StatusCode}).");
            return ((json["data"] as JArray) ?? new JArray())
                .Where(m => m["visibility"] == null || (string)m["visibility"] == "list")
                .Select(m => (string)m["slug"] ?? (string)m["id"]).Where(s => s != null).ToList();
        }

        async Task<string> PickModel()
        {
            try
            {
                var list = await Models();
                return list.Contains(RecommendedModel) ? RecommendedModel : list.FirstOrDefault() ?? RecommendedModel;
            }
            catch { return RecommendedModel; }
        }

        static async Task<JObject> PostForm(string url, Dictionary<string, string> form)
        {
            var res = await Http.PostAsync(url, new FormUrlEncodedContent(form));
            string text = await res.Content.ReadAsStringAsync();
            JObject json;
            try { json = JObject.Parse(text); } catch { json = new JObject { ["error"] = text }; }
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException((string)json["error_description"] ?? (string)json["error"]?["message"] ?? (string)json["error"] ?? $"HTTP {(int)res.StatusCode}");
            return json;
        }

        // --- Chat -----------------------------------------------------------------------------------------

        protected override object Extra() => new
        {
            signingIn, signInError, model = Account?.Model, signedIn = Account?.RefreshToken != null, account = Account?.Name,
        };

        public override void Reset()
        {
            lock (gate)
            {
                if (running) throw new InvalidOperationException("Stop the current answer first.");
                history.Clear();
            }
            ClearTranscript();
        }

        public override void Stop()
        {
            lock (gate) stop?.Cancel();
        }

        public override object Send(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Type a message first.");
            if (Account?.RefreshToken == null) throw new InvalidOperationException("Sign in to ChatGPT first.");
            lock (gate)
            {
                if (running) throw new InvalidOperationException("ChatGPT is still answering.");
                running = true;
                turnStarted = DateTime.Now;
                chatError = null;
                stop = new CancellationTokenSource();
                history.Add(new JObject { ["role"] = "user", ["content"] = new JArray { new JObject { ["type"] = "input_text", ["text"] = text } } });
            }
            AddMessage(new ChatMessage { Role = "user", Text = text });
            Task.Run(Loop);
            return Transcript();
        }

        async Task Loop()
        {
            string error = null;
            try
            {
                for (int turn = 0; turn < 30; turn++)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var output = await Respond(stop.Token);
                    var calls = output.Where(i => (string)i["type"] == "function_call").ToList();
                    if (calls.Count == 0) break;
                    foreach (var call in calls)
                    {
                        string name = (string)call["name"];
                        JObject args;
                        try { args = JObject.Parse((string)call["arguments"] ?? "{}"); }
                        catch { args = new JObject(); }
                        if (stop.IsCancellationRequested)
                        {
                            // Every call needs an output or the next request is refused.
                            lock (gate) history.Add(new JObject { ["type"] = "function_call_output", ["call_id"] = call["call_id"], ["output"] = "Not run: the user pressed Stop." });
                            continue;
                        }
                        var msg = AddMessage(new ChatMessage { Role = "tool", Tool = name, Args = args, Done = false });
                        var watch = Stopwatch.StartNew();
                        var r = await tools.Call(name, args, "chatgpt");
                        JToken result = r.ImagePng == null
                            ? (JToken)(r.IsError ? "Error: " + r.Text : r.Text)
                            : new JArray
                            {
                                new JObject { ["type"] = "input_text", ["text"] = r.Text },
                                new JObject { ["type"] = "input_image", ["image_url"] = "data:image/png;base64," + r.ImagePng },
                            };
                        lock (gate)
                        {
                            msg.Done = true;
                            msg.Ms = watch.ElapsedMilliseconds;
                            msg.Error = r.IsError ? r.Text : null;
                            if (name == "propose_changes" && !r.IsError)
                                try { msg.Text = (string)JObject.Parse(r.Text)["proposal"]?["id"]; } catch { }
                            history.Add(new JObject { ["type"] = "function_call_output", ["call_id"] = call["call_id"], ["output"] = result });
                        }
                        Changed();
                    }
                }
            }
            catch (Exception ex)
            {
                if (stop.IsCancellationRequested) error = null;
                else error = Hub.Inner(ex).Message;
            }
            if (stop.IsCancellationRequested) AddMessage(new ChatMessage { Role = "note", Text = "Stopped." });
            FinishTurn(error);
        }

        // One Responses request, streamed; returns its output items (already added to the history).
        async Task<List<JObject>> Respond(CancellationToken cancel)
        {
            List<JObject> input;
            lock (gate) input = history.Select(h => (JObject)h.DeepClone()).ToList();
            var body = new JObject
            {
                ["model"] = Account?.Model ?? RecommendedModel,
                ["instructions"] = Tools.Instructions + " Keep answers short and practical; the user is a mechanical engineer.",
                ["input"] = new JArray(input),
                ["tools"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "namespace",
                        ["name"] = "solidworks",
                        ["description"] = "The user's open SolidWorks model, its parameter sheet and design rules.",
                        ["tools"] = new JArray(tools.All.Select(t => new JObject
                        {
                            ["type"] = "function", ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Schema, ["strict"] = false,
                        })),
                    },
                },
                ["store"] = false,
                ["stream"] = true,
                ["include"] = new JArray("reasoning.encrypted_content"),
            };
            var req = new HttpRequestMessage(HttpMethod.Post, Resource + "/responses") { Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await AccessToken());
            var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!res.IsSuccessStatusCode)
            {
                string err = await res.Content.ReadAsStringAsync();
                string msg;
                try { msg = (string)JObject.Parse(err)["error"]?["message"]; } catch { msg = null; }
                if (res.StatusCode == HttpStatusCode.Unauthorized) accessToken = null;
                throw new InvalidOperationException($"ChatGPT: {msg ?? err} ({(int)res.StatusCode})");
            }

            ChatMessage live = null;
            JObject completed = null;
            using (cancel.Register(() => res.Dispose()))
            using (var reader = new StreamReader(await res.Content.ReadAsStreamAsync(), Encoding.UTF8))
            {
                string line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:")) continue;
                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;
                    JObject ev;
                    try { ev = JObject.Parse(data); } catch { continue; }
                    switch ((string)ev["type"])
                    {
                        case "response.output_text.delta":
                            if (live == null) live = AddMessage(new ChatMessage { Role = "assistant", Text = "", Done = false });
                            AppendText(live, (string)ev["delta"]);
                            break;
                        case "response.completed":
                            completed = (JObject)ev["response"];
                            break;
                        case "response.incomplete":
                            throw new InvalidOperationException("ChatGPT stopped before finishing: " + (string)ev["response"]?["incomplete_details"]?["reason"]);
                        case "response.failed":
                            var code = (string)ev["response"]?["error"]?["code"];
                            throw new InvalidOperationException(code == "subscription_sharing_usage_limit_exceeded" ? "You've reached this app's ChatGPT usage limit (set in ChatGPT Settings > Usage)." :
                                code == "subscription_sharing_usage_unavailable" ? "ChatGPT plan usage isn't available for this account right now." :
                                "ChatGPT: " + ((string)ev["response"]?["error"]?["message"] ?? code ?? "the request failed."));
                        case "error":
                            throw new InvalidOperationException("ChatGPT: " + ((string)ev["message"] ?? (string)ev["error"]?["message"] ?? "error"));
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (completed == null) throw new InvalidOperationException("The connection to ChatGPT dropped before the answer finished.");
            var items = ((completed["output"] as JArray) ?? new JArray()).OfType<JObject>().ToList();
            Flush();
            lock (gate)
            {
                if (live != null)
                {
                    live.Done = true;
                    // The final text is authoritative (deltas can be throttled mid-word).
                    live.Text = string.Concat(items.Where(i => (string)i["type"] == "message")
                        .SelectMany(i => (i["content"] as JArray) ?? new JArray()).Where(c => (string)c["type"] == "output_text").Select(c => (string)c["text"]));
                }
                foreach (var item in items)
                {
                    // Nothing is stored server-side (store=false), so item ids can't be referenced; reasoning keeps its
                    // encrypted content so the model can carry its reasoning across tool calls.
                    var copy = (JObject)item.DeepClone();
                    if ((string)copy["type"] != "reasoning") copy.Remove("id");
                    copy.Remove("status");
                    history.Add(copy);
                }
            }
            Changed();
            return items;
        }

        // --- Helpers ----------------------------------------------------------------------------------------

        static string Random(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return B64Url(b);
        }

        static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        static byte[] FromB64Url(string s)
        {
            s = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
        }

        static string Protect(string s) => s == null ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
        static string Unprotect(string s) => s == null ? null : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser));
    }
}
