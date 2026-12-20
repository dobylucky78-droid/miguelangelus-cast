// (0.1.31) Câmera USB (webcam) como imagem de cena e, se ela tiver motor (UVC PTZ, como a EMEET PIXY), como câmera PTZ.
// Spec da cena: "webcam:<nome do dispositivo no Windows>" (ex.: "webcam:EMEET PIXY").
// Imagem: FFmpeg (LGPL, processo separado) lendo a câmera pelo DirectShow e entregando BGRA já no tamanho da saída.
//   Só abre a câmera enquanto a cena está à vista (Preview, Programa, miniatura ou camada no ar) e solta 10 s depois,
//   para o OBS, o Meet ou o aplicativo da câmera poderem usá-la quando o Cast não está mostrando.
// Motor: IAMCameraControl do DirectShow (pan, tilt, zoom, foco, exposição) e IAMVideoProcAmp (brilho, contraste…).
//   Funciona mesmo com a câmera aberta por outro programa (testado com a PIXY sendo capturada pelo FFmpeg).
//   A tela e o joystick continuam mandando comandos VISCA (os mesmos das câmeras de rede): aqui eles viram passos
//   pequenos de posição, ~20 por segundo. A câmera USB não guarda posições: as "posições" ficam no Cast (CameraCfg.Memoria).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace MiguelAngelusCast.Motor
{
    // ---------- a imagem ----------
    public sealed class FonteWebcam : Fonte
    {
        readonly string nome; readonly int L, A, qps;
        readonly object trava = new object();
        readonly Imagem saida;
        byte[] pronta; long seqPronta, seqEntregue;
        long ultimoPedido = -100000;   // só abre a câmera quando alguém pedir a imagem
        volatile bool parar;
        readonly Thread linha;

        // (0.1.33) a câmera que segue (Pixy) olha o mesmo quadro que a cena recebe: sem abrir a câmera duas vezes
        static readonly ConcurrentDictionary<string, FonteWebcam> vivas = new ConcurrentDictionary<string, FonteWebcam>(StringComparer.OrdinalIgnoreCase);
        /// <summary>(0.1.35) tamanho pedido à câmera USB ("1280x720" ou "1920x1080"); vem de saida.json → webcamResolucao.</summary>
        public static string Resolucao = "1280x720";
        public static FonteWebcam Viva(string nome) => string.IsNullOrEmpty(nome) ? null : vivas.TryGetValue(nome, out var f) ? f : null;

        public FonteWebcam(string nome, int l, int a, int qps)
        {
            this.nome = nome; L = l; A = a; this.qps = Math.Clamp(qps, 15, 60);
            vivas[nome] = this;
            Spec = "webcam:" + nome; Estado = "abrindo";
            saida = new Imagem(l, a); Desenho.Preto(saida);
            linha = new Thread(Laco) { IsBackground = true, Name = "webcam " + nome };
            linha.Start();
        }

        public override Imagem Atual()
        {
            Interlocked.Exchange(ref ultimoPedido, Environment.TickCount64);
            lock (trava)
            {
                if (pronta != null && seqPronta != seqEntregue)
                {
                    Buffer.BlockCopy(pronta, 0, saida.Px, 0, Math.Min(pronta.Length, saida.Px.Length));
                    seqEntregue = seqPronta; Seq++;
                }
            }
            return saida;
        }

        bool Pedida(int ms) => Environment.TickCount64 - Interlocked.Read(ref ultimoPedido) < ms;

        // (0.1.37) a câmera aparece na lista do Windows? A lista é lida ao abrir o Cast e quando se clica em
        // "Procurar equipamentos" nos Ajustes (pedido do usuário em 20/12/2026: nada de ficar procurando o tempo todo).
        static volatile List<string> listaEquip;
        public static List<string> Equipamentos(bool procurarDeNovo = false)
        {
            if (listaEquip == null || procurarDeNovo)
            {
                listaEquip = DShow.Cameras();
                Registro.Info("equipamentos: câmeras USB " + (listaEquip.Count == 0 ? "— nenhuma" : string.Join(", ", listaEquip)));
            }
            return listaEquip;
        }
        bool Instalada() => Equipamentos().Any(c => string.Equals(c, nome, StringComparison.OrdinalIgnoreCase));

        void Laco()
        {
            bool comTamanho = true; int falhas = 0;
            while (!parar)
            {
                if (!Pedida(10000)) { if (Estado != "em espera") Estado = "em espera"; Thread.Sleep(200); continue; }
                if (!System.IO.File.Exists(Transmissor.Ffmpeg)) { Estado = "FFmpeg não encontrado"; Thread.Sleep(2000); continue; }
                // (0.1.37) Missa de 20/12/2026: a cena pedia uma PIXY que não existe no computador da igreja e o FFmpeg era aberto
                // e falhava a cada ~10 s a Missa inteira. Câmera fora da lista do Windows: não abre nada até alguém clicar em
                // "Procurar equipamentos" nos Ajustes (ou abrir o Cast de novo).
                if (!Instalada())
                {
                    const string fora = "câmera não conectada a este computador (Ajustes → Procurar equipamentos)";
                    if (Estado != fora) { Estado = fora; Registro.Info("webcam " + nome + ": não está conectada a este computador; não vou tentar abrir"); }
                    Thread.Sleep(1000);
                    continue;
                }
                Estado = "abrindo";
                bool chegou = Rodar(comTamanho);
                if (parar) break;
                if (!chegou)
                {
                    // algumas webcams não aceitam 1920×1080/30: tenta do jeito que a câmera quiser
                    if (comTamanho) { comTamanho = false; continue; }
                    falhas++; comTamanho = true;
                    Estado = "câmera ocupada por outro programa (OBS, Meet…) ou desligada";
                    Thread.Sleep(Math.Min(10000, 2000 * falhas));
                }
                else falhas = 0;
            }
        }

        // roda o FFmpeg até a cena sair de vista ou a câmera cair; devolve se chegou algum quadro
        bool Rodar(bool comTamanho)
        {
            var esc = nome.Replace("\"", "");
            // (0.1.35) pede 1280×720 à câmera: o canto 👤 e o "Só eu" no Meet não precisam de 1080p, e a decodificação
            // do MJPEG em 1080p pesava ~11% do i7 4ª geração no teste de 15/12
            var entrada = comTamanho ? $"-video_size {Resolucao} -framerate 30 " : "";
            var vf = $"fps={qps},scale={L}:{A}:force_original_aspect_ratio=decrease,pad={L}:{A}:(ow-iw)/2:(oh-ih)/2,format=bgra";
            var args = $"-hide_banner -nostats -loglevel error -f dshow -rtbufsize 64M {entrada}-i video=\"{esc}\" -an -vf \"{vf}\" -f rawvideo -";
            Process p = null; bool chegou = false;
            try
            {
                p = new Process { StartInfo = new ProcessStartInfo(Transmissor.Ffmpeg, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
                string erro = null;
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) erro = e.Data; };
                p.Start(); p.BeginErrorReadLine();
                var s = p.StandardOutput.BaseStream; int tam = L * A * 4;
                var buf = new byte[tam];
                // quem fecha o FFmpeg quando a cena sai de vista
                var proc = p;
                var vigia = new Thread(() =>
                {
                    try { while (!parar && !proc.HasExited && Pedida(10000)) Thread.Sleep(250); if (!proc.HasExited) proc.Kill(); }
                    catch { }   // o FFmpeg já terminou (câmera ocupada, desligada…) e foi descartado: nada a fazer
                }) { IsBackground = true };
                vigia.Start();
                while (true)
                {
                    int lido = 0;
                    while (lido < tam) { int r = s.Read(buf, lido, tam - lido); if (r <= 0) break; lido += r; }
                    if (lido < tam) break;
                    lock (trava)
                    {
                        var velho = pronta; pronta = buf; seqPronta++;
                        buf = velho != null && velho.Length == tam ? velho : new byte[tam];
                    }
                    if (!chegou) { chegou = true; Estado = "ok"; Registro.Info("webcam aberta: " + nome + (comTamanho ? " (" + Resolucao.Replace('x', '×') + ")" : "")); }
                }
                if (chegou && !parar && Pedida(10000)) Registro.Info("webcam parou: " + nome + (erro != null ? " — " + erro : ""));
                else if (!chegou && erro != null) Registro.Info("webcam não abriu: " + nome + " — " + erro);
            }
            catch (Exception e) { Registro.Erro("webcam " + nome, e); }
            finally { try { if (p != null && !p.HasExited) p.Kill(); } catch { } try { p?.Dispose(); } catch { } }
            return chegou;
        }

        // cópia reduzida (largura até 960) do quadro mais novo, se mudou; mantém a câmera aberta enquanto o rastreio pede
        public bool Espiar(ref byte[] destino, out int largura, out int altura, ref long ultimo)
        {
            Interlocked.Exchange(ref ultimoPedido, Environment.TickCount64);
            int f = Math.Max(1, (L + 959) / 960); largura = L / f; altura = A / f;
            lock (trava)
            {
                if (pronta == null || seqPronta == ultimo || Estado != "ok") return false;
                int tam = largura * altura * 4; if (destino == null || destino.Length != tam) destino = new byte[tam];
                if (f == 1) Buffer.BlockCopy(pronta, 0, destino, 0, Math.Min(tam, pronta.Length));
                else
                {
                    var o = pronta; var d = destino; int ol = L * 4, w = largura, ff = f;
                    for (int y = 0; y < altura; y++) { int si = y * ff * ol, di = y * w * 4; for (int x = 0; x < w; x++, di += 4) { int s = si + x * ff * 4; d[di] = o[s]; d[di + 1] = o[s + 1]; d[di + 2] = o[s + 2]; d[di + 3] = 255; } }
                }
                ultimo = seqPronta; return true;
            }
        }

        public override void Dispose() { parar = true; vivas.TryRemove(new KeyValuePair<string, FonteWebcam>(nome, this)); }
    }

    // ---------- DirectShow (só o necessário: listar as câmeras e abrir os controles) ----------
    static class DShow
    {
        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICreateDevEnum { [PreserveSig] int CreateClassEnumerator([In] ref Guid cat, out IEnumMoniker e, int flags); }
        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyBag { [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string nome, ref object val, IntPtr log); [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string nome, ref object val); }

        static readonly Guid ClsDevEnum = new Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        static readonly Guid CatVideo = new Guid("860BB310-5D01-11d0-BD3B-00A0C911CE86");
        static readonly Guid IidBaseFilter = new Guid("56a86895-0ad4-11ce-b03a-0020af0ba770");

        // (nome, objeto do filtro ou null)
        static IEnumerable<(string nome, IMoniker m)> Monikers()
        {
            var de = (ICreateDevEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsDevEnum));
            var cat = CatVideo;
            if (de.CreateClassEnumerator(ref cat, out var em, 0) != 0 || em == null) yield break;   // 1 = nenhuma câmera
            var m = new IMoniker[1];
            while (em.Next(1, m, IntPtr.Zero) == 0)
            {
                string nome = null;
                try
                {
                    var iid = typeof(IPropertyBag).GUID; m[0].BindToStorage(null, null, ref iid, out object bo);
                    object v = null; ((IPropertyBag)bo).Read("FriendlyName", ref v, IntPtr.Zero); nome = v as string;
                    Marshal.ReleaseComObject(bo);
                }
                catch { }
                if (!string.IsNullOrEmpty(nome)) yield return (nome, m[0]);
            }
        }

        public static List<string> Cameras()
        {
            var l = new List<string>();
            try { foreach (var (n, m) in Monikers()) { l.Add(n); Marshal.ReleaseComObject(m); } }
            catch (Exception e) { Registro.Erro("listar webcams", e); }
            return l;
        }

        public static object Abrir(string nome)
        {
            foreach (var (n, m) in Monikers())
            {
                try
                {
                    if (n != nome) continue;
                    var iid = IidBaseFilter; m.BindToObject(null, null, ref iid, out object f);
                    return f;
                }
                finally { Marshal.ReleaseComObject(m); }
            }
            return null;
        }
    }

    [ComImport, Guid("C6E13370-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAMCameraControl
    {
        [PreserveSig] int GetRange(int p, out int min, out int max, out int passo, out int padrao, out int flags);
        [PreserveSig] int Set(int p, int v, int flags);
        [PreserveSig] int Get(int p, out int v, out int flags);
    }
    [ComImport, Guid("C6E13360-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAMVideoProcAmp
    {
        [PreserveSig] int GetRange(int p, out int min, out int max, out int passo, out int padrao, out int flags);
        [PreserveSig] int Set(int p, int v, int flags);
        [PreserveSig] int Get(int p, out int v, out int flags);
    }

    // ---------- o motor de uma câmera USB ----------
    public sealed class Uvc
    {
        public sealed class Faixa { public int Min, Max, Passo, Padrao, Atual; public bool Auto, PodeAuto; }

        // controles que a tela mostra ("extras"): grupo c = IAMCameraControl, v = IAMVideoProcAmp
        public static readonly (string id, string nome, char grupo, int prop)[] Extras =
        {
            ("foco", "Foco", 'c', 6), ("exposicao", "Exposição", 'c', 4),
            ("brilho", "Brilho", 'v', 0), ("contraste", "Contraste", 'v', 1), ("saturacao", "Saturação", 'v', 3),
            ("nitidez", "Nitidez", 'v', 4), ("branco", "Balanço de branco", 'v', 7), ("contraluz", "Contraluz", 'v', 8), ("ganho", "Ganho", 'v', 9),
        };
        const int Pan = 0, Tilt = 1, Zoom = 4 - 1;   // CameraControl: Pan 0, Tilt 1, Roll 2, Zoom 3, Exposure 4, Iris 5, Focus 6
        const int Auto = 1, Manual = 2;

        static readonly ConcurrentDictionary<string, Uvc> abertas = new ConcurrentDictionary<string, Uvc>();
        public static Uvc Da(string nome) => string.IsNullOrEmpty(nome) ? null : abertas.GetOrAdd(nome, n => new Uvc(n));

        readonly string nome;
        readonly BlockingCollection<Action> fila = new BlockingCollection<Action>();
        object filtro; IAMCameraControl cc; IAMVideoProcAmp va;
        public Faixa FPan, FTilt, FZoom;
        public bool TemPtz => FPan != null || FTilt != null;
        public bool TemZoom => FZoom != null;
        public string Erro { get; private set; }

        // movimento contínuo (joystick, setas): velocidade por eixo em unidades por passo; alvo = ir até uma posição
        double vPan, vTilt, vZoom, vFoco; double pPan, pTilt, pZoom, pFoco;   // posição "fina" (fração) para andar devagar
        (int pan, int tilt, double vel)? alvo;
        DateTime ultimoSet = DateTime.MinValue;

        Uvc(string nome)
        {
            this.nome = nome;
            new Thread(Laco) { IsBackground = true, Name = "uvc " + nome }.Start();
            Rodar(() => Abrir()).Wait(3000);
        }

        Task Rodar(Action a) { var t = new TaskCompletionSource<bool>(); fila.Add(() => { try { a(); } finally { t.TrySetResult(true); } }); return t.Task; }
        Task<T> Rodar<T>(Func<T> f) { var t = new TaskCompletionSource<T>(); fila.Add(() => { try { t.TrySetResult(f()); } catch (Exception e) { t.TrySetException(e); } }); return t.Task; }

        void Abrir()
        {
            try
            {
                if (filtro != null) { try { Marshal.ReleaseComObject(filtro); } catch { } filtro = null; cc = null; va = null; }
                filtro = DShow.Abrir(nome);
                if (filtro == null) { Erro = "a câmera \"" + nome + "\" não está ligada neste computador"; return; }
                cc = filtro as IAMCameraControl; va = filtro as IAMVideoProcAmp;
                FPan = LerFaixa('c', Pan); FTilt = LerFaixa('c', Tilt); FZoom = LerFaixa('c', Zoom);
                if (FPan != null && FPan.Max - FPan.Min < 2) FPan = null;
                if (FTilt != null && FTilt.Max - FTilt.Min < 2) FTilt = null;
                if (FZoom != null && FZoom.Max - FZoom.Min < 2) FZoom = null;
                pPan = FPan?.Atual ?? 0; pTilt = FTilt?.Atual ?? 0; pZoom = FZoom?.Atual ?? 0;
                Erro = null;
                Registro.Info($"câmera USB {nome}: " + (TemPtz ? $"PTZ (pan {FPan?.Min}..{FPan?.Max}, tilt {FTilt?.Min}..{FTilt?.Max}" + (TemZoom ? $", zoom {FZoom.Min}..{FZoom.Max})" : ")") : "sem motor"));
            }
            catch (Exception e) { Erro = "não abri os controles da câmera: " + e.Message; Registro.Erro("uvc " + nome, e); }
        }

        Faixa LerFaixa(char grupo, int p)
        {
            int hr, min, max, passo, padrao, fl, v, fa;
            if (grupo == 'c') { if (cc == null) return null; hr = cc.GetRange(p, out min, out max, out passo, out padrao, out fl); if (hr != 0) return null; cc.Get(p, out v, out fa); }
            else { if (va == null) return null; hr = va.GetRange(p, out min, out max, out passo, out padrao, out fl); if (hr != 0) return null; va.Get(p, out v, out fa); }
            return new Faixa { Min = min, Max = max, Passo = Math.Max(1, passo), Padrao = padrao, Atual = v, PodeAuto = (fl & Auto) != 0, Auto = (fa & Auto) != 0 };
        }

        bool Set(char grupo, int p, int v, bool auto = false)
        {
            try
            {
                int hr = grupo == 'c' ? (cc?.Set(p, v, auto ? Auto : Manual) ?? -1) : (va?.Set(p, v, auto ? Auto : Manual) ?? -1);
                if (hr != 0 && grupo == 'c' && p <= Zoom) { Abrir(); hr = cc?.Set(p, v, Manual) ?? -1; }   // câmera foi desligada e ligada: abre de novo
                return hr == 0;
            }
            catch { Abrir(); return false; }
        }

        void Laco()
        {
            const int Ms = 50;   // 20 passos por segundo
            while (true)
            {
                if (fila.TryTake(out var a, Ms)) { try { a(); } catch (Exception e) { Registro.Erro("uvc " + nome, e); } continue; }
                try { Passo(); } catch (Exception e) { Registro.Erro("uvc passo " + nome, e); Thread.Sleep(500); }
            }
        }

        // um passo do movimento contínuo ou da ida até o alvo
        void Passo()
        {
            if (cc == null) return;
            bool mudouPt = false;
            if (alvo is { } al)
            {
                double dp = al.pan - pPan, dt = al.tilt - pTilt, d = Math.Max(Math.Abs(dp), Math.Abs(dt));
                if (d <= al.vel) { pPan = al.pan; pTilt = al.tilt; alvo = null; }
                else { pPan += dp / d * al.vel; pTilt += dt / d * al.vel; }
                mudouPt = true;
            }
            else if (vPan != 0 || vTilt != 0)
            {
                if (FPan != null) pPan = Math.Clamp(pPan + vPan, FPan.Min, FPan.Max);
                if (FTilt != null) pTilt = Math.Clamp(pTilt + vTilt, FTilt.Min, FTilt.Max);
                mudouPt = true;
            }
            if (mudouPt)
            {
                if (FPan != null) { int v = (int)Math.Round(pPan); if (v != FPan.Atual && Set('c', Pan, v)) FPan.Atual = v; }
                if (FTilt != null) { int v = (int)Math.Round(pTilt); if (v != FTilt.Atual && Set('c', Tilt, v)) FTilt.Atual = v; }
            }
            if (vFoco != 0 && LerFaixa('c', 6) is { } ff)
            {
                if (ff.Auto) pFoco = ff.Atual;
                pFoco = Math.Clamp(pFoco + vFoco * (ff.Max - ff.Min) / 100.0, ff.Min, ff.Max);
                Set('c', 6, (int)Math.Round(pFoco));
            }
            if (vZoom != 0 && FZoom != null)
            {
                pZoom = Math.Clamp(pZoom + vZoom, FZoom.Min, FZoom.Max);
                int v = (int)Math.Round(pZoom); if (v != FZoom.Atual && Set('c', Zoom, v)) FZoom.Atual = v;
            }
        }

        // ---------- comandos VISCA que chegam da tela, do joystick, do roteiro e do movimento programado ----------
        // devolve null (feito), um texto de erro, ou a resposta de uma pergunta (em Responder)
        public Task<string> Visca(CameraCfg c, byte[] cmd) => Rodar(() => ViscaAqui(c, cmd));

        string ViscaAqui(CameraCfg c, byte[] m)
        {
            if (cc == null) Abrir();
            if (cc == null) return Erro ?? "câmera USB sem controle";
            if (m.Length < 4 || m[0] != 0x81 || m[1] != 0x01) return null;
            double faixaP = FPan != null ? FPan.Max - FPan.Min : 300, faixaZ = FZoom != null ? FZoom.Max - FZoom.Min : 50;
            // mover: 81 01 06 01 vp vt dx dy FF (dx 1 = esquerda, 2 = direita; dy 1 = cima, 2 = baixo; 3 = parado)
            if (m[2] == 0x06 && m[3] == 0x01 && m.Length >= 9)
            {
                alvo = null;
                // velocidade 1..0x18 → de 1/60 a 1/6 da faixa por segundo
                double v(int vel, int max) => faixaP * (1 / 60.0 + (vel - 1) / (double)(max - 1) * (1 / 6.0 - 1 / 60.0)) / 20;
                vPan = m[6] == 1 ? -v(m[4], 0x18) : m[6] == 2 ? v(m[4], 0x18) : 0;
                // (0.1.33) o sobe e desce anda na proporção da faixa dele (antes usava a do giro e subia rápido demais)
                double fT = FTilt != null && FPan != null ? (FTilt.Max - FTilt.Min) / (double)Math.Max(1, FPan.Max - FPan.Min) : 1;
                vTilt = m[7] == 1 ? v(m[5], 0x14) * fT : m[7] == 2 ? -v(m[5], 0x14) * fT : 0;   // UVC: tilt positivo = para cima
                return null;
            }
            // zoom contínuo: 81 01 04 07 2p (aproximar) / 3p (afastar) / 00 (parar)
            if (m[2] == 0x04 && m[3] == 0x07 && m.Length >= 6)
            {
                if (FZoom == null) return null;
                int p = m[4] & 0x0F; double v = faixaZ * (1 / 8.0 + p / 7.0 * (1 / 2.0 - 1 / 8.0)) / 20;
                vZoom = (m[4] & 0xF0) == 0x20 ? v : (m[4] & 0xF0) == 0x30 ? -v : 0;
                return null;
            }
            // casa: 81 01 06 04 FF
            if (m[2] == 0x06 && m[3] == 0x04) { vPan = vTilt = 0; IrPara(FPan?.Padrao ?? 0, FTilt?.Padrao ?? 0, faixaP / 40); return null; }
            // posições: 81 01 04 3F 0x nn FF (00 apagar, 01 guardar, 02 chamar)
            if (m[2] == 0x04 && m[3] == 0x3F && m.Length >= 7)
            {
                var chave = m[5].ToString();
                lock (c.Memoria)
                {
                    if (m[4] == 0x01) { c.Memoria[chave] = new[] { FPan?.Atual ?? 0, FTilt?.Atual ?? 0, FZoom?.Atual ?? -1 }; return null; }
                    if (m[4] == 0x00) { c.Memoria.Remove(chave); return null; }
                    if (!c.Memoria.TryGetValue(chave, out var pos)) return "essa posição não foi guardada pelo Cast (câmera USB não guarda posições)";
                    vPan = vTilt = vZoom = 0;
                    if (FZoom != null && pos.Length > 2 && pos[2] >= 0 && Set('c', Zoom, Math.Clamp(pos[2], FZoom.Min, FZoom.Max))) { FZoom.Atual = Math.Clamp(pos[2], FZoom.Min, FZoom.Max); pZoom = FZoom.Atual; }
                    IrPara(pos[0], pos[1], faixaP / 40);
                }
                return null;
            }
            // posição exata: 81 01 06 02 vp vt [pan 4 díg] [tilt 4 díg] FF (com sinal, 16 bits)
            if (m[2] == 0x06 && m[3] == 0x02 && m.Length >= 15)
            {
                int pan = (short)Nib(m, 6, 4), tilt = (short)Nib(m, 10, 4);
                double vel = faixaP * (1 / 120.0 + (Math.Clamp((int)m[4], 1, 0x18) - 1) / 23.0 * (1 / 4.0 - 1 / 120.0)) / 20;
                vPan = vTilt = 0; IrPara(pan, tilt, vel); return null;
            }
            // zoom exato: 81 01 04 47 [4 díg] FF (0 a 0x4000 → faixa da câmera)
            if (m[2] == 0x04 && m[3] == 0x47 && m.Length >= 9)
            {
                if (FZoom == null) return null;
                int z = FZoom.Min + (int)Math.Round(Math.Clamp(Nib(m, 4, 4), 0, 0x4000) / (double)0x4000 * faixaZ);
                vZoom = 0; if (Set('c', Zoom, z)) FZoom.Atual = z; pZoom = z; return null;
            }
            // foco (os mesmos botões do joystick das câmeras de rede): 04 08 longe/perto/parar, 04 38 auto/manual, 04 18 um toque
            if (m[2] == 0x04 && m[3] == 0x08 && m.Length >= 6) { vFoco = (m[4] & 0xF0) == 0x20 ? 1 : (m[4] & 0xF0) == 0x30 ? -1 : 0; return null; }
            if (m[2] == 0x04 && m[3] == 0x38 && m.Length >= 6) { var f = LerFaixa('c', 6); if (f != null) Set('c', 6, f.Atual, m[4] == 0x02); return null; }
            if (m[2] == 0x04 && m[3] == 0x18) { var f = LerFaixa('c', 6); if (f != null) Set('c', 6, f.Atual, true); return null; }
            // brilho: 04 0E 00 (normal) / 02 (mais) / 03 (menos)
            if (m[2] == 0x04 && m[3] == 0x0E && m.Length >= 6)
            {
                var f = LerFaixa('v', 0); if (f == null) return null;
                int passo = Math.Max(f.Passo, (f.Max - f.Min) / 16);
                Set('v', 0, m[4] == 0x00 ? f.Padrao : Math.Clamp(f.Atual + (m[4] == 0x02 ? passo : -passo), f.Min, f.Max));
                return null;
            }
            // contraluz: 04 33 02 (liga) / 03 (desliga)
            if (m[2] == 0x04 && m[3] == 0x33 && m.Length >= 6) { var f = LerFaixa('v', 8); if (f != null) Set('v', 8, m[4] == 0x02 ? f.Max : f.Min); return null; }
            return null;   // o resto (menus da câmera…) não existe na câmera USB
        }

        void IrPara(int pan, int tilt, double vel)
        {
            if (FPan != null) pan = Math.Clamp(pan, FPan.Min, FPan.Max);
            if (FTilt != null) tilt = Math.Clamp(tilt, FTilt.Min, FTilt.Max);
            alvo = (pan, tilt, Math.Max(0.3, vel));
        }

        static int Nib(byte[] d, int de, int n) { int v = 0; for (int i = 0; i < n; i++) v = v << 4 | (d[de + i] & 0x0F); return v; }

        // perguntas VISCA: onde está (81 09 06 12) e o zoom (81 09 04 47); responde como uma câmera VISCA (90 50 … FF)
        public Task<byte[]> Responder(byte[] cmd) => Rodar(() =>
        {
            if (cc == null) Abrir();
            if (cc == null || cmd.Length < 5 || cmd[1] != 0x09) return (byte[])null;
            static void Dig(List<byte> l, int v) { for (int i = 3; i >= 0; i--) l.Add((byte)((v >> (4 * i)) & 0x0F)); }
            var r = new List<byte> { 0x90, 0x50 };
            if (cmd[2] == 0x06 && cmd[3] == 0x12)
            {
                int p = FPan?.Atual ?? 0, t = FTilt?.Atual ?? 0;
                if (cc.Get(Pan, out var gp, out _) == 0) p = gp;
                if (cc.Get(Tilt, out var gt, out _) == 0) t = gt;
                Dig(r, p & 0xFFFF); Dig(r, t & 0xFFFF);
            }
            else if (cmd[2] == 0x04 && cmd[3] == 0x47)
            {
                if (FZoom == null) return null;
                int z = FZoom.Atual; if (cc.Get(Zoom, out var gz, out _) == 0) z = gz;
                Dig(r, (int)Math.Round((z - FZoom.Min) / (double)Math.Max(1, FZoom.Max - FZoom.Min) * 0x4000));
            }
            else return null;
            r.Add(0xFF); return r.ToArray();
        });

        // ---------- extras (foco, exposição, brilho…) para a tela ----------
        public Task<object> Ler() => Rodar<object>(() =>
        {
            if (cc == null && va == null) Abrir();
            var l = new List<object>();
            foreach (var (id, n, g, p) in Extras)
            {
                var f = LerFaixa(g, p); if (f == null || f.Max <= f.Min) continue;
                l.Add(new { id, nome = n, min = f.Min, max = f.Max, passo = f.Passo, padrao = f.Padrao, valor = f.Atual, auto = f.Auto, podeAuto = f.PodeAuto });
            }
            return new { nome, ptz = TemPtz, zoom = TemZoom, erro = Erro, extras = l };
        });

        public Task<bool> Ajustar(string id, int? valor, bool auto) => Rodar(() =>
        {
            var e = Extras.FirstOrDefault(x => x.id == id); if (e.id == null) return false;
            var f = LerFaixa(e.grupo, e.prop); if (f == null) return false;
            int v = Math.Clamp(valor ?? f.Atual, f.Min, f.Max);
            return Set(e.grupo, e.prop, v, auto && f.PodeAuto);
        });

        public Task<bool> Padrao(string id) => Rodar(() =>
        {
            var e = Extras.FirstOrDefault(x => x.id == id); if (e.id == null) return false;
            var f = LerFaixa(e.grupo, e.prop); if (f == null) return false;
            return Set(e.grupo, e.prop, f.Padrao, f.PodeAuto);
        });

        public static List<string> Lista() => FonteWebcam.Equipamentos(true);   // (0.1.37) quem lista também atualiza a lista dos equipamentos
    }
}
