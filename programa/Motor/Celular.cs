// (0.1.20) Controle do Cast pelo celular: um servidor pequeno na rede local (Wi-Fi da igreja), com pareamento próprio.
//  GET  /                  página do controle (web\celular.html)
//  POST /api/parear        {codigo, nome} → {token}   (código de 4 números que aparece em Ajustes › MiguelAngelus e celulares)
//  GET  /api/estado?t=     o que está no Programa e no Preview, o momento do roteiro, live e gravação
//  POST /api/cmd?t=        {cmd}: proximo, anterior, transicao (só esses, por enquanto)
//  GET  /api/imagem?t=&q=  (1.0.1) JPEG pequeno do Preview (q=pv) ou do Programa (q=pg)
// Vem DESLIGADO. Só celulares pareados mandam comandos; os pareamentos ficam em celular.json (fora do backup e da nuvem).
// 5 códigos errados: código novo e 1 minuto sem aceitar pareamento. Cada código serve para um celular só.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MiguelAngelusCast.Motor
{
    public static class Celular
    {
        public const int PortaPadrao = 8941;
        // os comandos que o celular pode mandar (o resto dos botões do Cast fica só no computador, por enquanto)
        static readonly HashSet<string> permitidos = new HashSet<string> { "proximo", "anterior", "transicao", "estacao", "direto", "treino", "preview" };
        static readonly string arquivo = Path.Combine(Program.PastaDados, "celular.json");

        public sealed class Aparelho { public string Token { get; set; } = ""; public string Nome { get; set; } = "Celular"; public long Desde { get; set; } public long Visto { get; set; } }
        sealed class Cfg { public bool Ligado { get; set; } public int Porta { get; set; } = PortaPadrao; public List<Aparelho> Aparelhos { get; set; } = new List<Aparelho>(); }

        static Cfg cfg = new Cfg();
        static readonly object trava = new object();
        static TcpListener ouvinte;
        static int erros;
        static DateTime travadoAte = DateTime.MinValue;

        public static bool Ligado => cfg.Ligado;
        public static int Porta { get; private set; }
        public static string Codigo { get; private set; } = "";
        public static string Erro { get; private set; } = "";
        public static event Action Mudou;          // pareou, tirou, ligou/desligou: a tela de Ajustes se atualiza

        // o mesmo jeito dos botões do Stream Deck: a tela roda o comando e devolve o texto ("!" = não fez)
        public static Func<string, Dictionary<string, string>, string> Executar;
        public static Func<object> Estado;
        public static Func<bool, byte[]> Imagem;   // (1.0.1) true = Preview, false = Programa (JPEG; null = sem imagem)

        public static void Iniciar()
        {
            try { if (File.Exists(arquivo)) cfg = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(arquivo)) ?? new Cfg(); } catch { cfg = new Cfg(); }
            cfg.Aparelhos ??= new List<Aparelho>();
            if (cfg.Ligado) Abrir();
        }

        static void Salvar()
        {
            try { lock (trava) File.WriteAllText(arquivo, JsonSerializer.Serialize(cfg)); }
            catch (Exception e) { Registro.Erro("celular.json", e); }
        }

        public static void Ligar(bool sim)
        {
            cfg.Ligado = sim; Salvar();
            if (sim) Abrir(); else Fechar();
            Mudou?.Invoke();
        }

        static void Abrir()
        {
            if (ouvinte != null) return;
            Erro = "";
            NovoCodigo();
            for (int p = cfg.Porta; p < cfg.Porta + 10; p++)
            {
                // testes numa cópia (CAST_CELULAR_LOCAL=1): só no próprio computador, sem o aviso do Firewall
                var ip = Environment.GetEnvironmentVariable("CAST_CELULAR_LOCAL") == "1" ? IPAddress.Loopback : IPAddress.Any;
                try { ouvinte = new TcpListener(ip, p); ouvinte.Start(); Porta = p; break; }
                catch (SocketException) { ouvinte = null; }
            }
            if (ouvinte == null) { Erro = "porta " + cfg.Porta + " ocupada"; Registro.Info("celular: " + Erro); return; }
            if (cfg.Porta != Porta) { cfg.Porta = Porta; Salvar(); }
            Registro.Info("controle pelo celular ligado na porta " + Porta);
            var o = ouvinte;
            new Thread(() => Laco(o)) { IsBackground = true, Name = "celular" }.Start();
        }

        static void Fechar()
        {
            try { ouvinte?.Stop(); } catch { }
            ouvinte = null; Porta = 0; Codigo = "";
            Registro.Info("controle pelo celular desligado");
        }
        public static void Parar() { try { ouvinte?.Stop(); } catch { } }

        static void NovoCodigo() { Codigo = RandomNumberGenerator.GetInt32(0, 10000).ToString("0000"); Interlocked.Exchange(ref erros, 0); }

        public static List<Aparelho> Aparelhos() { lock (trava) return cfg.Aparelhos.Select(a => new Aparelho { Token = a.Token.Substring(0, 8), Nome = a.Nome, Desde = a.Desde, Visto = a.Visto }).ToList(); }
        public static void Tirar(string inicio)
        {
            lock (trava) cfg.Aparelhos.RemoveAll(a => a.Token.StartsWith(inicio ?? "\0", StringComparison.Ordinal));
            Salvar(); Mudou?.Invoke();
        }

        // endereços deste computador na rede (para o QR code e para digitar no celular)
        public static List<string> Enderecos()
        {
            var l = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var d = ni.Description.ToLowerInvariant();
                    if (d.Contains("virtual") || d.Contains("vmware") || d.Contains("hyper-v") || d.Contains("vpn") || d.Contains("tap-")) continue;
                    foreach (var u in ni.GetIPProperties().UnicastAddresses)
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address) && !u.Address.ToString().StartsWith("169.254."))
                            l.Add(u.Address.ToString());
                }
            }
            catch { }
            // a rede da igreja costuma ser 192.168.x.x: vem primeiro
            return l.Distinct().OrderBy(a => a.StartsWith("192.168.") ? 0 : a.StartsWith("10.") ? 1 : 2).ToList();
        }

        static void Laco(TcpListener o)
        {
            while (ouvinte == o)
            {
                TcpClient cli;
                try { cli = o.AcceptTcpClient(); } catch { return; }
                _ = Task.Run(() => Atender(cli));
            }
        }

        static async Task Atender(TcpClient cli)
        {
            using (cli)
            {
                try
                {
                    cli.ReceiveTimeout = 5000; cli.SendTimeout = 5000;
                    var s = cli.GetStream();
                    var (metodo, alvo, corpo) = Ler(s);
                    if (metodo == null) return;
                    int iq = alvo.IndexOf('?');
                    var caminho = Uri.UnescapeDataString(iq < 0 ? alvo : alvo.Substring(0, iq));
                    var q = iq < 0 ? "" : alvo.Substring(iq + 1);
                    string token = null;
                    foreach (var par in q.Split('&')) if (par.StartsWith("t=")) token = Uri.UnescapeDataString(par.Substring(2));

                    if (metodo == "GET" && (caminho == "/" || caminho == "/index.html"))
                    {
                        var p = Path.Combine(Program.Pasta, "web", "celular.html");
                        Responder(s, 200, "text/html; charset=utf-8", File.Exists(p) ? File.ReadAllBytes(p) : Encoding.UTF8.GetBytes("Página do celular não encontrada."));
                        return;
                    }
                    // o ícone do Cast (aba do navegador e atalho na tela inicial do celular)
                    if (metodo == "GET" && arquivos.TryGetValue(caminho, out var arq))
                    {
                        if (arq.tipo.StartsWith("application/manifest")) { Responder(s, 200, arq.tipo, Encoding.UTF8.GetBytes(Manifesto)); return; }
                        var p = Path.Combine(Program.Pasta, "web", "img", arq.nome);
                        if (File.Exists(p)) Responder(s, 200, arq.tipo, File.ReadAllBytes(p)); else Responder(s, 404, "text/plain", Encoding.UTF8.GetBytes("-"));
                        return;
                    }
                    if (caminho == "/api/parear" && metodo == "POST")
                    {
                        if (DateTime.UtcNow < travadoAte) { Json(s, 429, new { ok = false, motivo = "espera" }); return; }
                        string cod = "", nome = "";
                        try { using var d = JsonDocument.Parse(corpo); cod = Str(d.RootElement, "codigo").Trim(); nome = Str(d.RootElement, "nome").Trim(); } catch { }
                        if (cod.Length != 4 || cod != Codigo)
                        {
                            if (Interlocked.Increment(ref erros) >= 5) { NovoCodigo(); travadoAte = DateTime.UtcNow.AddMinutes(1); Mudou?.Invoke(); }
                            Json(s, 403, new { ok = false }); return;
                        }
                        if (nome.Length > 40) nome = nome.Substring(0, 40);
                        var novo = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
                        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        lock (trava) cfg.Aparelhos.Add(new Aparelho { Token = novo, Nome = nome == "" ? "Celular" : nome, Desde = agora, Visto = agora });
                        Salvar();
                        NovoCodigo();              // cada código serve para um celular só
                        Registro.Info("celular pareado: " + (nome == "" ? "Celular" : nome));
                        Mudou?.Invoke();
                        Json(s, 200, new { ok = true, token = novo });
                        return;
                    }
                    Aparelho ap = null;
                    if (!string.IsNullOrEmpty(token)) lock (trava) ap = cfg.Aparelhos.FirstOrDefault(a => a.Token == token);
                    if (caminho.StartsWith("/api/") && ap == null) { Json(s, 401, new { ok = false, motivo = "pareamento" }); return; }
                    if (ap != null)
                    {
                        var antes = ap.Visto; ap.Visto = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if (ap.Visto - antes > 60000) Mudou?.Invoke();       // "visto agora" na tela de Ajustes, sem inundar
                    }
                    if (caminho == "/api/estado" && metodo == "GET")
                    {
                        var est = await NaTela(() => Estado?.Invoke());
                        Responder(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = est != null, nome = ap.Nome, cast = est })));
                        return;
                    }
                    if (caminho == "/api/som" && metodo == "GET") { MandarSom(cli, s, ap.Nome); return; }
                    // (1.0.1) imagem do Preview (q=pv) ou do Programa (q=pg): JPEG pequeno (~320 px), tirado dos monitores que a
                    // tela do computador já recebe (nada é montado a mais). O celular pede ~2×/s enquanto as imagens estão ligadas.
                    if (caminho == "/api/imagem" && metodo == "GET")
                    {
                        bool pv = q.Split('&').Contains("q=pv");
                        byte[] jpg = null; try { jpg = Imagem?.Invoke(pv); } catch (Exception e) { Registro.Erro("celular: imagem", e); }
                        if (jpg == null) { Responder(s, 204, "text/plain", Array.Empty<byte>()); return; }
                        Responder(s, 200, "image/jpeg", jpg); return;
                    }
                    // (0.1.33) 🕹 joystick virtual: câmeras com motor e o movimento contínuo (o celular repete a cada ~200 ms; parou de chegar = para)
                    if (caminho == "/api/cameras" && metodo == "GET")
                    {
                        var cams = Cameras.Lista.Where(c => c.Usb || !string.IsNullOrWhiteSpace(c.Ip)).Select(c => new { id = c.Id, nome = c.Nome }).ToList();
                        Json(s, 200, new { ok = true, cams });
                        return;
                    }
                    if (caminho == "/api/ptz" && metodo == "POST")
                    {
                        string id = ""; double x = 0, y = 0, z = 0;
                        try
                        {
                            using var d = JsonDocument.Parse(corpo); var r = d.RootElement; id = Str(r, "cam");
                            if (r.TryGetProperty("x", out var vx) && vx.ValueKind == JsonValueKind.Number) x = Math.Clamp(vx.GetDouble(), -1, 1);
                            if (r.TryGetProperty("y", out var vy) && vy.ValueKind == JsonValueKind.Number) y = Math.Clamp(vy.GetDouble(), -1, 1);
                            if (r.TryGetProperty("z", out var vz) && vz.ValueKind == JsonValueKind.Number) z = Math.Clamp(vz.GetDouble(), -1, 1);
                        }
                        catch { }
                        var cam = Cameras.Achar(id);
                        if (cam == null) { Json(s, 404, new { ok = false, msg = "câmera não encontrada" }); return; }
                        var erro = await Mover(cam, x, y, z);
                        Json(s, 200, new { ok = erro == null, msg = erro ?? "" });
                        return;
                    }
                    if (caminho == "/api/cmd" && metodo == "POST")
                    {
                        string cmd = "";
                        string cena = "", qual = "";
                        try { using var d = JsonDocument.Parse(corpo); cmd = Str(d.RootElement, "cmd").Trim().ToLowerInvariant(); cena = Str(d.RootElement, "cena"); qual = Str(d.RootElement, "qual"); } catch { }
                        if (!permitidos.Contains(cmd)) { Json(s, 400, new { ok = false, msg = "comando não existe" }); return; }
                        var q2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["origem"] = "celular", ["aparelho"] = ap.Nome };
                        if (cmd == "direto" || cmd == "preview") { if (string.IsNullOrEmpty(cena)) { Json(s, 400, new { ok = false, msg = "qual cena?" }); return; } q2["cena"] = cena; }   // (0.1.33) tocar numa cena do treinamento
                        if (cmd == "treino") q2["qual"] = qual;
                        var resp = await NaTela(() => Executar?.Invoke(cmd, q2) ?? "!Cast ainda abrindo") as string;
                        bool ok = resp != null && !resp.StartsWith("!");
                        Json(s, 200, new { ok, msg = (resp ?? "o Cast não respondeu").TrimStart('!') });
                        return;
                    }
                    Responder(s, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("-"));
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (Exception e) { Registro.Erro("celular", e); }
            }
        }

        // ---------- (0.1.33) 🕹 joystick virtual ----------
        // x/y de -1 a 1 (direita/baixo positivos), z: +1 aproxima, -1 afasta. Comandos VISCA, os mesmos do joystick de verdade
        // (ViscaRede.Enviar respeita o "inverter" de cada câmera). Se o celular parar de mandar por 0,8 s (soltou, Wi-Fi caiu), para.
        static readonly Dictionary<string, (CameraCfg cam, DateTime visto, bool zoom)> andando = new Dictionary<string, (CameraCfg, DateTime, bool)>();
        static Timer vigiaPtz;
        static async Task<string> Mover(CameraCfg c, double x, double y, double z)
        {
            bool pt = Math.Abs(x) > 0.08 || Math.Abs(y) > 0.08, zm = Math.Abs(z) > 0.08;
            int vp = Math.Clamp((int)Math.Round(1 + Math.Abs(x) * Math.Abs(x) * 23), 1, 0x18), vt = Math.Clamp((int)Math.Round(1 + Math.Abs(y) * Math.Abs(y) * 19), 1, 0x14);
            byte dx = (byte)(Math.Abs(x) <= 0.08 ? 3 : x < 0 ? 1 : 2), dy = (byte)(Math.Abs(y) <= 0.08 ? 3 : y < 0 ? 1 : 2);
            bool estava; lock (andando) { estava = andando.TryGetValue(c.Id, out var a) && a.zoom; if (pt || zm) andando[c.Id] = (c, DateTime.UtcNow, zm); else andando.Remove(c.Id); }
            vigiaPtz ??= new Timer(_ => Vigiar(), null, 300, 300);
            var e = await ViscaRede.Enviar(c, new byte[] { 0x81, 0x01, 0x06, 0x01, (byte)vp, (byte)vt, dx, dy, 0xFF });
            if (zm) { int p = Math.Clamp((int)Math.Round(Math.Abs(z) * 7), 0, 7); e ??= await ViscaRede.Enviar(c, new byte[] { 0x81, 0x01, 0x04, 0x07, (byte)((z > 0 ? 0x20 : 0x30) | p), 0xFF }); }
            else if (estava) await ViscaRede.Enviar(c, new byte[] { 0x81, 0x01, 0x04, 0x07, 0x00, 0xFF });
            return e;
        }
        static void Vigiar()
        {
            List<(CameraCfg cam, DateTime visto, bool zoom)> parar;
            lock (andando) { parar = andando.Values.Where(a => (DateTime.UtcNow - a.visto).TotalMilliseconds > 800).ToList(); foreach (var a in parar) andando.Remove(a.cam.Id); }
            foreach (var a in parar)
            {
                _ = ViscaRede.Enviar(a.cam, new byte[] { 0x81, 0x01, 0x06, 0x01, 1, 1, 3, 3, 0xFF });
                if (a.zoom) _ = ViscaRede.Enviar(a.cam, new byte[] { 0x81, 0x01, 0x04, 0x07, 0x00, 0xFF });
            }
        }

        // ---------- (0.1.26, backlog 20.2) 🎧 ouvir a transmissão no celular ----------
        // GET /api/som?t= → áudio sem fim: PCM 16 bits, mono, 24 kHz (~384 kbps no Wi-Fi), o mesmo som que vai para a live
        // (fora do ar, a mesma mistura). A página toca pelo Web Audio com um colchão curto. Só celulares pareados; até 4.
        public static Som Som;
        static int ouvindo;
        public static int Ouvindo => ouvindo;
        static void MandarSom(TcpClient cli, Stream s, string nome)
        {
            if (Som == null) { Json(s, 503, new { ok = false }); return; }
            if (Interlocked.Increment(ref ouvindo) > 4) { Interlocked.Decrement(ref ouvindo); Json(s, 429, new { ok = false, motivo = "já tem 4 celulares ouvindo" }); return; }
            var fila = new System.Collections.Concurrent.BlockingCollection<byte[]>(new System.Collections.Concurrent.ConcurrentQueue<byte[]>());
            float resto = 0; bool temResto = false;
            Action<float[], int> receber = (a, n) =>
            {
                // 48 kHz estéreo → 24 kHz mono: média dos 2 lados e de 2 amostras seguidas (já corta o que passa de 12 kHz)
                int quadros = n / 2; var saida = new byte[(quadros / 2 + 1) * 2]; int k = 0;
                for (int i = 0; i < quadros; i++)
                {
                    float m = (a[i * 2] + a[i * 2 + 1]) * 0.5f;
                    if (!temResto) { resto = m; temResto = true; continue; }
                    float v = (resto + m) * 0.5f; temResto = false;
                    if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    short x = (short)(v * 32767); saida[k++] = (byte)x; saida[k++] = (byte)(x >> 8);
                }
                if (fila.Count > 50) return;                 // o celular não está dando conta (Wi-Fi fraco): pula, sem acumular atraso
                fila.Add(k == saida.Length ? saida : saida.AsSpan(0, k).ToArray());
            };
            Som.Retorno += receber; Som.OuvinteRetorno(true);
            Registro.Info("🎧 celular ouvindo: " + nome);
            Mudou?.Invoke();
            try
            {
                cli.NoDelay = true; cli.SendTimeout = 4000;
                var h = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nX-Som: pcm16le;24000;1\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                s.Write(Encoding.ASCII.GetBytes(h)); s.Flush();
                var junto = new MemoryStream();
                while (ouvinte != null)
                {
                    if (!fila.TryTake(out var b, 2000)) { if (!cli.Connected) break; continue; }
                    junto.SetLength(0); junto.Write(b);
                    while (junto.Length < 2400 && fila.TryTake(out var mais)) junto.Write(mais);   // até ~50 ms por envio
                    s.Write(junto.GetBuffer(), 0, (int)junto.Length);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                Som.Retorno -= receber; Som.OuvinteRetorno(false);
                Interlocked.Decrement(ref ouvindo);
                Registro.Info("🎧 celular parou de ouvir: " + nome);
                Mudou?.Invoke();
            }
        }

        static readonly Dictionary<string, (string nome, string tipo)> arquivos = new Dictionary<string, (string, string)>
        {
            ["/icone.svg"] = ("icone.svg", "image/svg+xml"), ["/favicon.ico"] = ("icone-192.png", "image/png"),
            ["/icone-192.png"] = ("icone-192.png", "image/png"), ["/icone-512.png"] = ("icone-512.png", "image/png"),
            ["/manifest.webmanifest"] = ("", "application/manifest+json"),
        };
        const string Manifesto = "{\"name\":\"MiguelAngelus Cast\",\"short_name\":\"Cast\",\"start_url\":\"/\",\"display\":\"standalone\"," +
            "\"background_color\":\"#0f1420\",\"theme_color\":\"#0f1420\",\"icons\":[{\"src\":\"/icone-192.png\",\"sizes\":\"192x192\",\"type\":\"image/png\"}," +
            "{\"src\":\"/icone-512.png\",\"sizes\":\"512x512\",\"type\":\"image/png\"},{\"src\":\"/icone.svg\",\"sizes\":\"any\",\"type\":\"image/svg+xml\"}]}";

        static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        static async Task<object> NaTela(Func<object> f)
        {
            if (Controle.NaTelaFn == null) return null;
            var t = Controle.NaTelaFn(f);
            var fim = await Task.WhenAny(t, Task.Delay(8000));
            return fim == t ? t.Result : null;
        }

        static (string, string, string) Ler(Stream s)
        {
            var buf = new byte[16384]; int n = 0, fim = -1;
            while (fim < 0)
            {
                if (n == buf.Length) return (null, null, null);
                int r = s.Read(buf, n, buf.Length - n); if (r <= 0) return (null, null, null);
                n += r;
                for (int i = Math.Max(0, n - r - 3); i + 3 < n; i++) if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10) { fim = i; break; }
            }
            var linhas = Encoding.ASCII.GetString(buf, 0, fim).Split("\r\n");
            var partes = linhas[0].Split(' ');
            if (partes.Length < 2) return (null, null, null);
            int tam = 0;
            foreach (var l in linhas.Skip(1))
                if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(l.Substring(15).Trim(), out tam);
            if (tam < 0 || tam > 4096) return (null, null, null);
            var corpo = new byte[tam];
            int ja = Math.Min(tam, n - fim - 4);
            Array.Copy(buf, fim + 4, corpo, 0, ja);
            while (ja < tam) { int r = s.Read(corpo, ja, tam - ja); if (r <= 0) break; ja += r; }
            return (partes[0], partes[1], Encoding.UTF8.GetString(corpo, 0, ja));
        }

        static void Json(Stream s, int cod, object o) => Responder(s, cod, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)));
        static void Responder(Stream s, int cod, string tipo, byte[] b)
        {
            var txt = cod == 200 ? "OK" : cod == 204 ? "No Content" : cod == 400 ? "Bad Request" : cod == 401 ? "Unauthorized" : cod == 403 ? "Forbidden" : cod == 404 ? "Not Found" : cod == 429 ? "Too Many Requests" : "Error";
            var h = $"HTTP/1.1 {cod} {txt}\r\nContent-Type: {tipo}\r\nContent-Length: {b.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            s.Write(Encoding.ASCII.GetBytes(h)); s.Write(b); s.Flush();
        }
    }
}
