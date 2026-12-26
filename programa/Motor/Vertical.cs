// (0.1.15) Etapa 2 dos cortes da homilia (backlog 7.2): versão EM PÉ (9:16, 1080×1920) dos momentos gravados à parte,
// recortada no padre e acompanhando o rosto dele, para Reels e Stories.
// Roda DEPOIS da Missa (com a live e a gravação desligadas), com prioridade baixa:
//  1) o FFmpeg entrega 4 quadros por segundo, pequenos (640×360), e o detector de rostos (YuNet) acha o rosto do padre
//     (o maior no começo; depois, o mais perto de onde ele estava: não pula para outra pessoa);
//  2) a "câmera virtual" só anda quando o rosto sai do meio do quadro em pé, e anda devagar (como um operador);
//  3) o FFmpeg recorta quadro a quadro (sendcmd + crop) e grava "<nome> (em pé).mp4" ao lado do original.
// Nada sai do computador. A assembleia não aparece: o quadro em pé fica só no padre.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiguelAngelusCast.Rastreio;

namespace MiguelAngelusCast.Motor
{
    public static class Vertical
    {
        public static volatile string Estado = "";          // aparece em Ajustes › Transmissão e embaixo do Ao vivo
        public static bool Rodando => tarefa != null && !tarefa.IsCompleted;
        static Task tarefa; static CancellationTokenSource cts;
        // vídeos que não deram (ex.: nenhum rosto): guardados em arquivo, para não tentar de novo a cada abertura do Cast
static string ArqFalhas => Path.Combine(Program.PastaDados, "em-pe-falhas.txt");
static readonly HashSet<string> falhou = LerFalhas();
static HashSet<string> LerFalhas()
{
    var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    try { if (File.Exists(ArqFalhas)) foreach (var l in File.ReadAllLines(ArqFalhas)) if (l.Trim() != "") h.Add(l.Trim()); } catch { }
    return h;
}
static void Falhou(string arq) { lock (falhou) { falhou.Add(arq); try { File.WriteAllLines(ArqFalhas, falhou); } catch { } } }
        public const string Sufixo = " (em pé)";
        const int Amostras = 4;                              // quadros analisados por segundo

        // o próximo momento gravado sem a versão em pé (dos últimos 7 dias)
        public static string Pendente(string pastaGravacao, string gravandoAgora)
        {
            try
            {
                var pasta = Path.Combine(pastaGravacao ?? "", "Momentos");
                if (!Directory.Exists(pasta)) return null;
                return Directory.GetFiles(pasta, "*.mp4")
                    .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith(Sufixo) && !f.EndsWith(".parcial.mp4"))
                    .Where(f => File.GetLastWriteTime(f) > DateTime.Now.AddDays(-7) && File.GetLastWriteTime(f) < DateTime.Now.AddSeconds(-20))
                    .Where(f => !string.Equals(f, gravandoAgora, StringComparison.OrdinalIgnoreCase) && !falhou.Contains(f))
                    .Where(f => !File.Exists(Destino(f)))
                    .OrderBy(File.GetLastWriteTime).FirstOrDefault();
            }
            catch { return null; }
        }
        public static string Destino(string f) => Path.Combine(Path.GetDirectoryName(f), Path.GetFileNameWithoutExtension(f) + Sufixo + ".mp4");

        public static void Iniciar(string arquivo, string codificador, Action mudou, double ini = -1, double fim = -1, string destino = null, int atrasoMs = 0)
        {
            if (Rodando) return;
            cts = new CancellationTokenSource(); var ct = cts.Token;
            tarefa = Task.Run(() =>
            {
                try { Fazer(arquivo, codificador, ct, mudou, ini, fim, destino, atrasoMs); }
                catch (OperationCanceledException) { Estado = "versão em pé interrompida (continua depois da Missa)"; }
                catch (Exception e) { Falhou(arquivo); Estado = "não deu para fazer a versão em pé de " + Path.GetFileName(arquivo) + ": " + e.Message; Registro.Erro("versão em pé", e); }
                mudou?.Invoke();
            });
        }
        // a live ou a gravação começou: para na hora (o computador é da transmissão)
        public static void Parar() { try { cts?.Cancel(); } catch { } }

        static void Fazer(string arq, string cod, CancellationToken ct, Action mudou, double ini = -1, double fim = -1, string destinoPedido = null, int atrasoMs = 0)
        {
            // (0.1.15) trecho de um vídeo qualquer (ex.: a Missa baixada do YouTube Studio): -ss/-to antes do -i
            var inv0 = CultureInfo.InvariantCulture;
            var corte = (ini > 0 ? $"-ss {ini.ToString("0.###", inv0)} " : "") + (fim > 0 ? $"-to {fim.ToString("0.###", inv0)} " : "");
            var nome = Path.GetFileNameWithoutExtension(arq);
            // (0.1.26, backlog 19) vídeo de celular que JÁ está em pé: não procura rosto nem recorta; só ajusta para 1080×1920 30 q/s
            // e, se for HDR (iPhone/Android gravam assim), converte as cores — senão sai acinzentado — e fica bem mais leve
            var info = Sondar(arq);
            if (info.EmPe) { FazerDireto(arq, cod, ct, mudou, corte, ini, fim, destinoPedido, atrasoMs, info); return; }
            Estado = $"versão em pé de \"{nome}\": procurando o rosto…"; mudou?.Invoke();
            Registro.Info("versão em pé: começando " + arq);
            // ---------- 1) onde está o rosto, 4 vezes por segundo ----------
            const int W = 640, H = 360;
            var xs = new List<float>();   // centro do rosto (0..1 da largura) por amostra; NaN = sem rosto
            using (var rostos = new Rostos(Path.Combine(Program.Pasta, "modelos"), 1))
            using (var p = Abrir($"-hide_banner -loglevel error {corte}-i \"{arq}\" -an -vf setpts=PTS-STARTPTS,fps={Amostras},scale={W}:{H} -f rawvideo -pix_fmt bgra pipe:1", true))
            {
                var buf = new byte[W * H * 4]; var s = p.StandardOutput.BaseStream;
                float ant = float.NaN; var sw = Stopwatch.StartNew();
                while (true)
                {
                    if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
                    int lidos = 0;
                    while (lidos < buf.Length) { int n = s.Read(buf, lidos, buf.Length - lidos); if (n <= 0) break; lidos += n; }
                    if (lidos < buf.Length) break;
                    var l = rostos.Detectar(buf, W, H, 0.6f);
                    Rosto escolhido = null;
                    if (l.Count > 0)
                        escolhido = float.IsNaN(ant)
                            ? l.OrderByDescending(r => r.W * r.H).First()
                            // continuidade: o mais perto de onde estava, a menos que esteja longe demais (aí o maior)
                            : l.OrderBy(r => Math.Abs(r.Cx / W - ant) - r.W / W).First();
                    float x = escolhido == null ? float.NaN : escolhido.Cx / W;
                    if (!float.IsNaN(x) && !float.IsNaN(ant) && Math.Abs(x - ant) > 0.35f && l.Count > 1) x = float.NaN;   // salto grande com outra gente no quadro: ignora
                    xs.Add(x); if (!float.IsNaN(x)) ant = x;
                    if (xs.Count % (Amostras * 30) == 0) { Estado = $"versão em pé de \"{nome}\": procurando o rosto… {xs.Count / Amostras / 60}:{xs.Count / Amostras % 60:00} analisados"; mudou?.Invoke(); }
                }
                p.WaitForExit(5000);
                Registro.Info($"versão em pé: {xs.Count} amostras em {sw.Elapsed.TotalSeconds:0} s, rosto em {xs.Count(v => !float.IsNaN(v))}");
            }
            if (xs.Count == 0) throw new Exception("o vídeo não abriu");
            if (xs.All(float.IsNaN)) throw new Exception("nenhum rosto encontrado no vídeo");

            // ---------- 2) a câmera virtual: anda só quando o rosto sai do meio, e devagar ----------
            int L = 1920, A = 1080;   // a gravação do Cast é sempre na resolução da saída; o recorte usa a proporção
            (L, A) = Tamanho(arq) ?? (L, A);
            int cw = (int)Math.Round(A * 9.0 / 16 / 2) * 2;     // largura do recorte (1080 → 608)
            float primeiro = xs.First(v => !float.IsNaN(v));
            double c = primeiro * L, alvo = c, folga = cw * 0.18;
            var centros = new double[xs.Count];
            for (int i = 0; i < xs.Count; i++)
            {
                if (!float.IsNaN(xs[i])) { double f = xs[i] * L; if (Math.Abs(f - c) > folga) alvo = f; else if (Math.Abs(f - alvo) > folga) alvo = f; }
                c += (alvo - c) * 0.18;                           // ~1,5 s para chegar
                if (Math.Abs(alvo - c) < 2) alvo = c;
                centros[i] = Math.Clamp(c, cw / 2.0, L - cw / 2.0);
            }
            // média móvel de 1 s: tira os tremidos
            var suave = new double[centros.Length];
            for (int i = 0; i < centros.Length; i++)
            {
                int a = Math.Max(0, i - 2), b = Math.Min(centros.Length - 1, i + 2);
                double soma = 0; for (int k = a; k <= b; k++) soma += centros[k]; suave[i] = soma / (b - a + 1);
            }

            // ---------- 3) recorta e grava ----------
            var pasta = Path.GetDirectoryName(destinoPedido ?? arq);
            var cmds = Path.Combine(Path.GetTempPath(), "cast-empe-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            var sb = new StringBuilder(); var inv = CultureInfo.InvariantCulture;
            const int qps = 30;
            int totalQ = (int)Math.Ceiling(suave.Length * (double)qps / Amostras);
            for (int q = 0; q < totalQ; q++)
            {
                double pos = q * (double)Amostras / qps; int i0 = Math.Min((int)pos, suave.Length - 1), i1 = Math.Min(i0 + 1, suave.Length - 1);
                double cx = suave[i0] + (suave[i1] - suave[i0]) * (pos - i0);
                int x = (int)Math.Round(cx - cw / 2.0); x = Math.Clamp(x, 0, L - cw);
                sb.Append((q / (double)qps).ToString("0.000", inv)).Append(" crop x ").Append(x).Append(";\n");
            }
            File.WriteAllText(cmds, sb.ToString());
            var destino = destinoPedido ?? Destino(arq); var parcial = Path.Combine(pasta, Path.GetFileNameWithoutExtension(destino) + ".parcial.mp4");
            int x0 = (int)Math.Clamp(Math.Round(suave[0] - cw / 2.0), 0, L - cw);
            var dur = suave.Length / (double)Amostras;
            Estado = $"versão em pé de \"{nome}\": gravando…"; mudou?.Invoke();
            try
            {
                var nomeCmds = Path.GetFileName(cmds);
                var args = $"-hide_banner -loglevel error -stats_period 2 -stats -y {corte}-i \"{arq}\" " +
                           $"-vf \"setpts=PTS-STARTPTS,sendcmd=f={nomeCmds},crop=w={cw}:h={A}:x={x0}:y=0,scale=1080:1920:flags=lanczos{(info.Hdr ? "," + Tonemap : "")},setsar=1,format=yuv420p\" " +
                           $"-af {FiltroSom(atrasoMs)} {Transmissor.ArgsVideo(cod, 8000)} -r {qps} -shortest -c:a aac -b:a 160k -movflags +faststart{(info.Hdr ? Bt709 : "")} \"{parcial}\"";
                Gravar(args, parcial, destino, dur, $"versão em pé de \"{nome}\": gravando…", ct, mudou);
            }
            finally { try { File.Delete(cmds); } catch { } }
            Estado = $"✔ versão em pé pronta: {Path.GetFileName(destino)}";
            Registro.Info("versão em pé pronta: " + destino);
        }

        // (0.1.26) HDR (PQ/HLG, 10 bits) → SDR BT.709, depois de reduzir para 1080×1920 (bem mais rápido que em 4K)
        const string Tonemap = "zscale=t=linear:npl=203,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";
        const string Bt709 = " -color_primaries bt709 -color_trc bt709 -colorspace bt709";

        public sealed class InfoVideo { public int W, H; public bool EmPe, Hdr; public double Dur; }
        // tamanho já girado (celular grava deitado com "rotation 90"), se é HDR e a duração
        public static InfoVideo Sondar(string arq)
        {
            var r = new InfoVideo();
            try
            {
                using var p = new Process { StartInfo = new ProcessStartInfo(Transmissor.Ffmpeg, $"-hide_banner -i \"{arq}\"") { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true } };
                p.Start(); var t = p.StandardError.ReadToEnd(); p.WaitForExit(5000);
                var m = System.Text.RegularExpressions.Regex.Match(t, @"Video:.*?(\d{3,5})x(\d{3,5})");
                if (m.Success) { r.W = int.Parse(m.Groups[1].Value); r.H = int.Parse(m.Groups[2].Value); }
                var rot = System.Text.RegularExpressions.Regex.Match(t, @"rotat(?:e|ion)[^\d-]*(-?\d+)");
                if (rot.Success && Math.Abs(int.Parse(rot.Groups[1].Value)) % 180 == 90) (r.W, r.H) = (r.H, r.W);
                r.EmPe = r.W > 0 && r.H > r.W * 1.2;
                r.Hdr = System.Text.RegularExpressions.Regex.IsMatch(t, @"smpte2084|arib-std-b67");
                var d = System.Text.RegularExpressions.Regex.Match(t, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
                if (d.Success) r.Dur = int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60 + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
            }
            catch { }
            return r;
        }

        // vídeo já em pé: ajusta e grava (sem rosto, sem recorte que anda)
        static void FazerDireto(string arq, string cod, CancellationToken ct, Action mudou, string corte, double ini, double fim, string destinoPedido, int atrasoMs, InfoVideo info)
        {
            var nome = Path.GetFileNameWithoutExtension(arq);
            Registro.Info($"versão em pé: \"{nome}\" já está em pé ({info.W}×{info.H}{(info.Hdr ? ", HDR" : "")}): só ajustar");
            var destino = destinoPedido ?? Destino(arq);
            var parcial = Path.Combine(Path.GetDirectoryName(destino), Path.GetFileNameWithoutExtension(destino) + ".parcial.mp4");
            double dur = (fim > 0 ? fim : info.Dur) - Math.Max(0, ini);
            var vf = "setpts=PTS-STARTPTS,scale=1080:1920:force_original_aspect_ratio=increase:flags=lanczos,crop=1080:1920" + (info.Hdr ? "," + Tonemap : "") + ",setsar=1,format=yuv420p";
            var args = $"-hide_banner -loglevel error -stats_period 2 -stats -y {corte}-i \"{arq}\" -vf \"{vf}\" -af {FiltroSom(atrasoMs)} " +
                       $"{Transmissor.ArgsVideo(cod, 8000)} -r 30 -shortest -c:a aac -b:a 160k -movflags +faststart{(info.Hdr ? Bt709 : "")} \"{parcial}\"";
            Gravar(args, parcial, destino, dur, $"\"{nome}\" já está em pé: ajustando{(info.Hdr ? " as cores (HDR) e" : "")} o tamanho…", ct, mudou);
            Estado = $"✔ pronto: {Path.GetFileName(destino)} (aba ✂ Cortes)";
            Registro.Info("versão em pé (direta) pronta: " + destino);
        }

        static void Gravar(string args, string parcial, string destino, double dur, string rotulo, CancellationToken ct, Action mudou)
        {
            try { GravarUmaVez(args, parcial, destino, dur, rotulo, ct, mudou); }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                // (13/12/2026) a NVIDIA não abriu (driver velho, placa ocupada…): faz de novo pelo processador, mais devagar, mas sai
                var nv = Transmissor.ArgsVideo("h264_nvenc", 8000);
                if (!args.Contains(nv)) throw;
                Registro.Info("versão em pé: a NVIDIA não gravou; tentando de novo pelo processador (OpenH264)");
                GravarUmaVez(args.Replace(nv, Transmissor.ArgsVideo("libopenh264", 8000)), parcial, destino, dur, rotulo + " (pelo processador)", ct, mudou);
            }
        }

        static void GravarUmaVez(string args, string parcial, string destino, double dur, string rotulo, CancellationToken ct, Action mudou)
        {
            Estado = rotulo; mudou?.Invoke();
            using var p = Abrir(args, false, Path.GetTempPath(), args.Contains("h264_nvenc") ? Transmissor.FfmpegPara("h264_nvenc") : null);
            string linha;
            while ((linha = p.StandardError.ReadLine()) != null)
            {
                if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } p.WaitForExit(3000); try { File.Delete(parcial); } catch { } ct.ThrowIfCancellationRequested(); }
                var m = System.Text.RegularExpressions.Regex.Match(linha, @"time=(\d+):(\d+):(\d+)");
                if (m.Success && dur > 0)
                {
                    var t = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
                    Estado = $"{rotulo} {Math.Min(99, (int)(t * 100 / dur))}%"; mudou?.Invoke();
                }
                else if (!linha.StartsWith("frame=") && linha.Trim() != "") Registro.Info("ffmpeg (em pé): " + linha);
            }
            p.WaitForExit();
            if (p.ExitCode != 0 || !File.Exists(parcial)) { try { File.Delete(parcial); } catch { } throw new Exception("o FFmpeg não conseguiu gravar (detalhes no registro)"); }
            File.Move(parcial, destino, true);
        }

        // (0.1.15) acerto do som de vídeos de fora (OBS/YouTube): + atrasa a voz (a imagem vem depois), − adianta
        static string FiltroSom(int ms)
        {
            if (ms > 0) return $"\"asetpts=PTS-STARTPTS,adelay={ms}:all=1\"";
            if (ms < 0) return $"\"atrim=start={(-ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS\"";
            return "asetpts=PTS-STARTPTS";
        }

        // (25/12/2026) acerto do som de um corte JÁ PRONTO: a imagem (com a legenda) é copiada como está, só o som anda.
        // Leva segundos (não recodifica o vídeo). O corte antigo vai para a Lixeira do Windows; para desfazer, aplicar o contrário.
        public static void AjustarSom(string arq, int ms, Action<string, string> pronto)
        {
            if (Rodando || ms == 0 || !File.Exists(arq)) return;
            ms = Math.Clamp(ms, -2000, 2000);
            cts = new CancellationTokenSource(); var ct = cts.Token;
            tarefa = Task.Run(() =>
            {
                string erro = null;
                var parcial = Path.Combine(Path.GetDirectoryName(arq), Path.GetFileNameWithoutExtension(arq) + ".parcial.mp4");
                try
                {
                    // + atrasa a voz (silêncio no começo); − adianta (corta o começo do som e completa o fim com silêncio)
                    var af = ms > 0 ? $"adelay={ms}:all=1"
                        : $"atrim=start={(-ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS,apad";
                    var args = $"-hide_banner -loglevel error -y -i \"{arq}\" -map 0:v:0 -map 0:a:0 -c:v copy -af \"{af}\" -c:a aac -b:a 160k -shortest -movflags +faststart \"{parcial}\"";
                    Estado = $"acertando o som de \"{Path.GetFileNameWithoutExtension(arq)}\" ({(ms > 0 ? "+" : "")}{ms} ms)…";
                    using (var p = Abrir(args, false, Path.GetTempPath()))
                    {
                        string linha;
                        while ((linha = p.StandardError.ReadLine()) != null)
                        {
                            if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
                            if (linha.Trim() != "") Registro.Info("ffmpeg (som do corte): " + linha);
                        }
                        p.WaitForExit();
                        if (p.ExitCode != 0 || !File.Exists(parcial) || new FileInfo(parcial).Length < 1000) throw new Exception("o FFmpeg não conseguiu gravar (detalhes no registro)");
                    }
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(arq, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    File.Move(parcial, arq, true);
                    Estado = $"✔ som do corte {(ms > 0 ? "atrasado" : "adiantado")} {Math.Abs(ms)} ms";
                    Registro.Info($"som do corte acertado ({ms} ms): {arq}");
                }
                catch (OperationCanceledException) { erro = "interrompido"; Estado = ""; }
                catch (Exception e) { erro = e.Message; Estado = "não deu para acertar o som: " + e.Message; Registro.Erro("acertar som do corte", e); }
                try { if (File.Exists(parcial)) File.Delete(parcial); } catch { }
                pronto?.Invoke(arq, erro);
            });
        }

        // (0.1.42) momento gravado com o som baixo (Natal de 25/12/2026: homilia a −32 dB, parecia muda): sobe para o volume
        // de vídeo de internet (−16 LUFS) e tira o ronco abaixo de 80 Hz. A imagem é copiada como está; o original vai para
        // a Lixeira do Windows. Roda depois da Missa, antes da versão em pé (que assim já sai com o som bom).
        public static void NivelarSom(string arq, Action<string, string> pronto)
        {
            if (Rodando || !File.Exists(arq)) return;
            cts = new CancellationTokenSource(); var ct = cts.Token;
            tarefa = Task.Run(() =>
            {
                string erro = null;
                var parcial = Path.Combine(Path.GetDirectoryName(arq), Path.GetFileNameWithoutExtension(arq) + ".parcial.mp4");
                try
                {
                    var args = $"-hide_banner -loglevel error -y -i \"{arq}\" -map 0:v:0 -map 0:a:0 -c:v copy -af \"highpass=f=80,loudnorm=I=-16:TP=-1.5:LRA=11\" -ar 48000 -c:a aac -b:a 160k -movflags +faststart \"{parcial}\"";
                    Estado = $"nivelando o som de \"{Path.GetFileNameWithoutExtension(arq)}\" (ficou baixo)…";
                    using (var p = Abrir(args, false, Path.GetTempPath()))
                    {
                        string linha;
                        while ((linha = p.StandardError.ReadLine()) != null)
                        {
                            if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
                            if (linha.Trim() != "") Registro.Info("ffmpeg (nivelar momento): " + linha);
                        }
                        p.WaitForExit();
                        if (p.ExitCode != 0 || !File.Exists(parcial) || new FileInfo(parcial).Length < 1000) throw new Exception("o FFmpeg não conseguiu gravar (detalhes no registro)");
                    }
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(arq, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    File.Move(parcial, arq, true);
                    Estado = $"✔ som de \"{Path.GetFileNameWithoutExtension(arq)}\" nivelado (o original foi para a Lixeira)";
                    Registro.Info("som do momento nivelado (original na Lixeira): " + arq);
                }
                catch (OperationCanceledException) { erro = "interrompido"; Estado = ""; }
                catch (Exception e) { erro = e.Message; Estado = "não deu para nivelar o som: " + e.Message; Registro.Erro("nivelar som do momento", e); }
                try { if (File.Exists(parcial)) File.Delete(parcial); } catch { }
                pronto?.Invoke(arq, erro);
            });
        }

        static Process Abrir(string args, bool saida, string pasta = null, string exe = null)
        {
            var p = new Process { StartInfo = new ProcessStartInfo(exe ?? Transmissor.Ffmpeg, args) { UseShellExecute = false, RedirectStandardOutput = saida, RedirectStandardError = !saida, CreateNoWindow = true, WorkingDirectory = pasta ?? "" } };
            p.Start();
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            return p;
        }

        // largura × altura do vídeo (pela primeira linha "Stream ... Video: ..., 1920x1080")
        static (int, int)? Tamanho(string arq)
        {
            try
            {
                using var p = new Process { StartInfo = new ProcessStartInfo(Transmissor.Ffmpeg, $"-hide_banner -i \"{arq}\"") { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true } };
                p.Start(); var t = p.StandardError.ReadToEnd(); p.WaitForExit(5000);
                var m = System.Text.RegularExpressions.Regex.Match(t, @"Video:.*?(\d{3,5})x(\d{3,5})");
                return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
            }
            catch { return null; }
        }
    }
}
