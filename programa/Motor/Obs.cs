// (0.1.40) Modo OBS: o Cast comanda o OBS pelo obs-websocket 5 (Ferramentas › Configurações do servidor WebSocket, porta
// 4455). Pedido do backlog (0.1.37, "comandar o OBS por obs-websocket"): na igreja o OBS ainda é o oficial; com isto o
// roteiro, o MiguelAngelus, o Stream Dock, o joystick e o celular do Cast trocam também a cena do OBS, e (se escolhido) os
// botões ● Transmitir e ⏺ Gravar do Cast ligam/desligam os do OBS. Feito do zero pelo protocolo público (nada do código
// do OBS). A senha é digitada pelo usuário e fica no Cofre (DPAPI); nunca vai para o registro nem para a nuvem.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace MiguelAngelusCast.Motor
{
    public sealed class ObsCfg
    {
        public bool Ligado { get; set; }
        public string Endereco { get; set; } = "127.0.0.1";
        public int Porta { get; set; } = 4455;
        public bool SeguirCenas { get; set; } = true;     // a cena que entra no ar no Cast troca a do OBS
        public bool Botoes { get; set; }                  // ● Transmitir / ⏺ Gravar do Cast comandam os do OBS
        // cena do Cast (id) → cena do OBS (nome); vazio = a de mesmo nome; "-" = não troca
        public Dictionary<string, string> Cenas { get; set; } = new Dictionary<string, string>();
    }

    public sealed class Obs : IDisposable
    {
        public const string ChaveSenha = "obs-senha";
        static readonly string arquivo = Path.Combine(Program.PastaDados, "obs.json");   // deste computador (fora da nuvem)
        public ObsCfg Cfg { get; private set; }
        public volatile string Estado = "desligado";
        public bool Conectado { get; private set; }
        public List<string> CenasObs { get; private set; } = new List<string>();
        public string CenaAtual { get; private set; } = "";
        public bool Transmitindo { get; private set; }
        public bool Gravando { get; private set; }
        public string Versao { get; private set; } = "";
        public event Action Mudou;

        ClientWebSocket ws; CancellationTokenSource cts; Thread laco;
        readonly SemaphoreSlim envio = new SemaphoreSlim(1, 1);
        readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode>> pendentes = new ConcurrentDictionary<string, TaskCompletionSource<JsonNode>>();
        long proxId;

        public Obs()
        {
            try { Cfg = File.Exists(arquivo) ? JsonSerializer.Deserialize<ObsCfg>(File.ReadAllText(arquivo)) : null; } catch (Exception e) { Registro.Erro("ler obs.json", e); }
            Cfg ??= new ObsCfg(); Cfg.Cenas ??= new Dictionary<string, string>();
        }
        public void Salvar() { try { File.WriteAllText(arquivo, JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true })); } catch (Exception e) { Registro.Erro("gravar obs.json", e); } }

        // liga/desliga a conexão conforme Cfg.Ligado (e reconecta se o endereço/senha mudaram)
        public void Aplicar()
        {
            Parar();
            if (!Cfg.Ligado) { Estado = "desligado"; Mudou?.Invoke(); return; }
            cts = new CancellationTokenSource(); var c = cts.Token;
            laco = new Thread(() => Laco(c)) { IsBackground = true, Name = "obs" }; laco.Start();
        }
        void Parar()
        {
            try { cts?.Cancel(); } catch { }
            try { ws?.Abort(); } catch { }
            Conectado = false; Transmitindo = Gravando = false;
            foreach (var p in pendentes.Values) p.TrySetResult(null);
            pendentes.Clear();
        }
        public void Dispose() => Parar();

        void Laco(CancellationToken c)
        {
            string ultimo = null;
            while (!c.IsCancellationRequested)
            {
                string erro = null;
                try { Sessao(c).Wait(); }
                catch (Exception e) { erro = (e is AggregateException a ? a.InnerException : e)?.Message; }
                Conectado = false;
                foreach (var p in pendentes.Values) p.TrySetResult(null);
                pendentes.Clear();
                if (c.IsCancellationRequested) break;
                if (Estado.StartsWith("conectado")) Estado = "o OBS fechou ou caiu (tentando de novo a cada 5 s)";
                else if (Estado == "conectando") Estado = "o OBS não respondeu em " + Cfg.Endereco + ":" + Cfg.Porta + " — ele está aberto, com o servidor WebSocket ligado? (tentando de novo a cada 5 s)";
                if (Estado != ultimo) { Registro.Info("OBS: " + Estado + (erro != null && !Estado.Contains(erro) ? " [" + erro + "]" : "")); ultimo = Estado; }
                Mudou?.Invoke();
                for (int i = 0; i < 50 && !c.IsCancellationRequested; i++) Thread.Sleep(100);
            }
        }

        async Task Sessao(CancellationToken c)
        {
            Estado = "conectando"; Mudou?.Invoke();
            ws = new ClientWebSocket(); ws.Options.AddSubProtocol("obswebsocket.json");
            using (var limite = CancellationTokenSource.CreateLinkedTokenSource(c)) { limite.CancelAfter(5000); await ws.ConnectAsync(new Uri($"ws://{Cfg.Endereco}:{Cfg.Porta}"), limite.Token); }
            // 1) Hello (op 0): versão e, se o OBS pede senha, o desafio
            var hello = await Receber(c) ?? throw new Exception("o OBS não respondeu");
            if ((int?)hello["op"] != 0) throw new Exception("resposta inesperada do OBS");
            var d = hello["d"]; Versao = (string)d?["obsWebSocketVersion"] ?? "";
            var ident = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = 1 | 4 | 64 };   // Geral + Cenas + Saídas
            var aut = d?["authentication"];
            if (aut != null)
            {
                var senha = Cofre.Ler(ChaveSenha);
                if (string.IsNullOrEmpty(senha)) { Estado = "o OBS pede senha: digite a senha do servidor WebSocket nos Ajustes › OBS"; await Fechar(); throw new Exception(Estado); }
                ident["authentication"] = Autenticacao(senha, (string)aut["salt"], (string)aut["challenge"]);
            }
            await Mandar(new JsonObject { ["op"] = 1, ["d"] = ident }, c);
            var ok = await Receber(c);
            if (ok == null || (int?)ok["op"] != 2)
            {
                Estado = ws.CloseStatus == (WebSocketCloseStatus)4009 ? "senha do OBS errada (Ajustes › OBS)" : "o OBS recusou a conexão" + (ws.CloseStatusDescription is string s && s.Length > 0 ? ": " + s : "");
                throw new Exception(Estado);
            }
            Conectado = true; Estado = "conectado" + (Versao != "" ? " (obs-websocket " + Versao + ")" : ""); Registro.Info("OBS: " + Estado); Mudou?.Invoke();
            // 2) o estado atual, num fio à parte (as respostas chegam pelo laço abaixo)
            _ = Task.Run(async () => { await LerCenas(); await LerSaidas(); });
            // 3) laço de mensagens: respostas (op 7) e eventos (op 5)
            while (!c.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var m = await Receber(c);
                if (m == null) break;
                int op = (int?)m["op"] ?? -1; var dd = m["d"];
                if (op == 7) { var id = (string)dd?["requestId"]; if (id != null && pendentes.TryRemove(id, out var t)) t.TrySetResult(dd); }
                else if (op == 5) Evento((string)dd?["eventType"], dd?["eventData"]);
            }
        }

        void Evento(string tipo, JsonNode d)
        {
            switch (tipo)
            {
                case "CurrentProgramSceneChanged": CenaAtual = (string)d?["sceneName"] ?? CenaAtual; break;
                case "SceneListChanged": case "SceneCreated": case "SceneRemoved": case "SceneNameChanged": _ = LerCenas(); return;
                case "StreamStateChanged": Transmitindo = (bool?)d?["outputActive"] ?? Transmitindo; break;
                case "RecordStateChanged": Gravando = (bool?)d?["outputActive"] ?? Gravando; break;
                case "ExitStarted": Estado = "o OBS está fechando"; break;
                default: return;
            }
            Mudou?.Invoke();
        }

        async Task LerCenas()
        {
            var r = await Pedir("GetSceneList");
            if (r?["responseData"] is JsonNode rd)
            {
                // a lista vem de baixo para cima (como no OBS, a última é a do topo): inverte para ficar na ordem da tela
                CenasObs = (rd["scenes"] as JsonArray)?.Select(x => (string)x?["sceneName"]).Where(x => x != null).Reverse().ToList() ?? new List<string>();
                CenaAtual = (string)rd["currentProgramSceneName"] ?? CenaAtual;
                Mudou?.Invoke();
            }
        }
        async Task LerSaidas()
        {
            var s = await Pedir("GetStreamStatus"); if (s?["responseData"]?["outputActive"] is JsonNode a) Transmitindo = (bool)a;
            var g = await Pedir("GetRecordStatus"); if (g?["responseData"]?["outputActive"] is JsonNode b) Gravando = (bool)b;
            Mudou?.Invoke();
        }

        // manda um pedido e espera a resposta (até 5 s); null se não conectado / sem resposta
        public async Task<JsonNode> Pedir(string tipo, JsonObject dados = null)
        {
            if (!Conectado || ws == null) return null;
            var id = "c" + Interlocked.Increment(ref proxId).ToString(CultureInfo.InvariantCulture);
            var t = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendentes[id] = t;
            var d = new JsonObject { ["requestType"] = tipo, ["requestId"] = id };
            if (dados != null) d["requestData"] = dados;
            try { await Mandar(new JsonObject { ["op"] = 6, ["d"] = d }, CancellationToken.None); }
            catch { pendentes.TryRemove(id, out _); return null; }
            var fim = await Task.WhenAny(t.Task, Task.Delay(5000));
            if (fim != t.Task) { pendentes.TryRemove(id, out _); Registro.Info("OBS: sem resposta para " + tipo); return null; }
            var r = t.Task.Result;
            if (r?["requestStatus"]?["result"] is JsonNode ok && !(bool)ok)
                Registro.Info($"OBS: {tipo} recusado ({(string)r["requestStatus"]["comment"] ?? (string)r["requestStatus"]["code"]?.ToString()})");
            return r;
        }
        static bool Deu(JsonNode r) => r?["requestStatus"]?["result"] is JsonNode ok && (bool)ok;

        // ---------- o que o Cast pede ----------
        // nome da cena do OBS para uma cena do Cast: a escolhida nos Ajustes ou, sem escolha, a de mesmo nome (sem acento/maiúscula)
        public string CenaPara(CenaCfg c)
        {
            if (c == null) return null;
            if (Cfg.Cenas.TryGetValue(c.Id, out var n) && !string.IsNullOrEmpty(n)) return n == "-" ? null : n;
            var alvo = Normal(c.Nome);
            return CenasObs.FirstOrDefault(x => Normal(x) == alvo);
        }
        static string Normal(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var f = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            return new string(f.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && (char.IsLetterOrDigit(ch) || ch == ' ')).ToArray()).Trim();
        }

        // a cena entrou no ar no Cast
        public void CenaNoAr(CenaCfg c)
        {
            if (!Conectado || !Cfg.SeguirCenas) return;
            var nome = CenaPara(c);
            if (nome == null || nome == CenaAtual) return;
            _ = Task.Run(async () =>
            {
                var r = await Pedir("SetCurrentProgramScene", new JsonObject { ["sceneName"] = nome });
                if (Deu(r)) { CenaAtual = nome; Registro.Info($"OBS: cena \"{nome}\" (do Cast: {c.Nome})"); Mudou?.Invoke(); }
            });
        }

        public async Task<string> Transmitir(bool ligar)
        {
            if (!Conectado) return "o OBS não está conectado (Ajustes › OBS)";
            if (ligar == Transmitindo) return null;
            var r = await Pedir(ligar ? "StartStream" : "StopStream");
            if (!Deu(r)) return "o OBS não " + (ligar ? "começou" : "parou") + " a transmissão" + Comentario(r);
            Registro.Info("OBS: transmissão " + (ligar ? "ligada" : "desligada") + " pelo Cast");
            return null;
        }
        public async Task<string> Gravar(bool ligar)
        {
            if (!Conectado) return "o OBS não está conectado (Ajustes › OBS)";
            if (ligar == Gravando) return null;
            var r = await Pedir(ligar ? "StartRecord" : "StopRecord");
            if (!Deu(r)) return "o OBS não " + (ligar ? "começou" : "parou") + " a gravação" + Comentario(r);
            Registro.Info("OBS: gravação " + (ligar ? "ligada" : "desligada") + " pelo Cast");
            return null;
        }
        static string Comentario(JsonNode r) => r == null ? " (sem resposta)" : r["requestStatus"]?["comment"] is JsonNode c ? $" ({(string)c})" : "";

        // ---------- protocolo ----------
        // senha → base64(sha256(senha + salt)) → base64(sha256(isso + challenge))
        static string Autenticacao(string senha, string salt, string desafio)
        {
            using var h = SHA256.Create();
            var segredo = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(senha + salt)));
            return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(segredo + desafio)));
        }
        async Task Mandar(JsonObject m, CancellationToken c)
        {
            var b = Encoding.UTF8.GetBytes(m.ToJsonString());
            await envio.WaitAsync(c);
            try { await ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, c); }
            finally { envio.Release(); }
        }
        async Task<JsonNode> Receber(CancellationToken c)
        {
            var buf = new byte[16384]; using var ms = new MemoryStream();
            while (true)
            {
                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), c);
                if (r.MessageType == WebSocketMessageType.Close) { await Fechar(); return null; }
                ms.Write(buf, 0, r.Count);
                if (r.EndOfMessage) break;
            }
            try { return JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray())); } catch { return null; }
        }
        async Task Fechar() { try { if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived) await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { } }

        public object Js() => new
        {
            tipo = "obs", ligado = Cfg.Ligado, endereco = Cfg.Endereco, porta = Cfg.Porta, seguirCenas = Cfg.SeguirCenas, botoes = Cfg.Botoes,
            temSenha = Cofre.Tem(ChaveSenha), estado = Estado, conectado = Conectado, cenasObs = CenasObs, cenaAtual = CenaAtual,
            transmitindo = Transmitindo, gravando = Gravando, mapa = Cfg.Cenas
        };
    }
}
