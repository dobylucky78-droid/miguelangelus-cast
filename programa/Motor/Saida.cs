// Gravar e transmitir. O programa da mesa é codificado UMA vez (FFmpeg, em MPEG-TS) e repassado a um
// "retransmissor" por destino (YouTube, Facebook, Instagram, gravação). Se um destino cai, só ele reconecta.
// As chaves ficam no Cofre (criptografadas) e nunca aparecem no registro.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MiguelAngelusCast.Motor
{
    public sealed class DestinoCfg
    {
        public string Id { get; set; }
        public string Nome { get; set; }
        public string Tipo { get; set; }          // youtube | facebook | instagram | rtmp
        public string Servidor { get; set; }
        public bool Ligado { get; set; } = true;
    }

    public sealed class SaidaCfg
    {
        public int Kbps { get; set; } = 4500;
        public int KbpsAudio { get; set; } = 160;
        public string Codificador { get; set; } = "auto";
        public string CodificadorDetectado { get; set; }
        public string PastaGravacao { get; set; }
        public bool GravarMomentos { get; set; } = true;   // (0.1.15) grava à parte os momentos marcados (a Homilia vem marcada)
        // (MAT-0037) fora do ar, grava sozinho o momento marcado seguindo o telão do MiguelAngelus (sem operador no Cast)
        public bool MomentosPeloTelao { get; set; }
        public bool FazerEmPe { get; set; } = true;       // (0.1.15) depois da Missa, faz a versão em pé (9:16) dos momentos gravados
        public bool GravarComLive { get; set; }            // (0.1.18) grava a Missa inteira junto com a transmissão (começa e para com ela)
        // (0.1.19) backlog 9.2: escolha única de quando a gravação da Missa inteira liga sozinha:
        //   "" nunca (de fábrica) | "live" junto com a transmissão (= GravarComLive) | "camera" quando a 1ª câmera entra no
        //   Programa | "horario" no horário da celebração, GravarAntesMin minutos antes. null = arquivo antigo (vem do GravarComLive)
        public string GravarAuto { get; set; }
        public int GravarAntesMin { get; set; } = 5;
        public bool QualidadeAuto { get; set; } = true;   // (0.1.23) baixa a taxa sozinho se o YouTube/computador não derem conta
        public bool NdiSaida { get; set; }                // (0.1.37) a imagem do programa sai por NDI (para o OBS)
        public bool NdiComMesa { get; set; }              // (0.1.40) com o som da mesa (Meet/Teams pelo NDI Webcam)
        // (0.1.25) resolução do que sai (live E gravações: o codificador é um só): 1080 ou 720. A mesa continua em 1080p.
        // Missa de 29/11/2026 19h: OpenH264 a 1800 kbps em 1080p deixou o som perfeito mas a imagem borrada; 720p na mesma taxa fica nítido.
        public int AlturaSaida { get; set; } = 1080;
        public List<DestinoCfg> Destinos { get; set; } = new List<DestinoCfg>();
    }

    public static class Servidores
    {
        public static string Padrao(string tipo) => tipo switch
        {
            "youtube" => "rtmp://a.rtmp.youtube.com/live2",
            "facebook" => "rtmps://live-api-s.facebook.com:443/rtmp/",
            _ => ""
        };
    }

    public sealed class Transmissor : IDisposable
    {
        static readonly string arquivoCfg = Path.Combine(Program.PastaDados, "saida.json");
        public static string Ffmpeg => Path.Combine(Program.Pasta, "ffmpeg", "ffmpeg.exe");
        public SaidaCfg Cfg { get; private set; }
        readonly object trava = new object();

        int L, A, Qps;
        Process cod; Thread escritor, leitor, erros;
        volatile bool codRodando;
        public bool Codificando => codRodando;   // (0.1.37) para o Fôlego
        byte[] yuvPronto, yuvTrab; volatile bool temQuadro;
        readonly Dictionary<string, Retransmissor> rets = new Dictionary<string, Retransmissor>();
        public bool AoVivo { get; private set; }
        public bool Gravando { get; private set; }
        Stopwatch relAr, relGrav; string arquivoGravacao;
        public string TempoAr => relAr == null ? "" : relAr.Elapsed.ToString(@"hh\:mm\:ss");      // (0.1.6) teclas do Stream Dock
        public string TempoGrav => relGrav == null ? "" : relGrav.Elapsed.ToString(@"hh\:mm\:ss");
        public long QuadrosEnviados, QuadrosPerdidos; public string CodUsado = "", ErroCod = "";
        public event Action Mudou;
        public Som Som;                                  // de onde vem o áudio (sem ele: silêncio)
        NamedPipeServerStream canoAudio; Thread escritorAudio; static int nCano;
        long audioPular;                                 // quadros de áudio a pular junto com o vídeo (mantém a sincronia)

        public Transmissor()
        {
            try { if (File.Exists(arquivoCfg)) Cfg = JsonSerializer.Deserialize<SaidaCfg>(File.ReadAllText(arquivoCfg)); } catch (Exception e) { Registro.Erro("ler saida.json", e); }
            Cfg ??= new SaidaCfg();
            // (0.1.21) o h264_mf guardado pelo automático é esquecido logo ao abrir (o Ajustes já mostra a nova escolha depois da 1ª live/teste)
            if (Cfg.CodificadorDetectado == "h264_mf") Cfg.CodificadorDetectado = null;
            if (Cfg.Destinos.Count == 0)
            {
                Cfg.Destinos.Add(new DestinoCfg { Id = "youtube", Nome = "YouTube", Tipo = "youtube", Servidor = Servidores.Padrao("youtube") });
                Cfg.Destinos.Add(new DestinoCfg { Id = "facebook", Nome = "Facebook", Tipo = "facebook", Servidor = Servidores.Padrao("facebook") });
                Cfg.Destinos.Add(new DestinoCfg { Id = "instagram", Nome = "Instagram", Tipo = "instagram", Servidor = "", Ligado = false });
            }
            Cfg.PastaGravacao ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MiguelAngelus Cast");
            Cfg.GravarAuto ??= Cfg.GravarComLive ? "live" : "";
            if (!ModosGravarAuto.Contains(Cfg.GravarAuto)) Cfg.GravarAuto = "";
            Cfg.GravarComLive = Cfg.GravarAuto == "live";
            if (Cfg.AlturaSaida != 720) Cfg.AlturaSaida = 1080;
        }
        // (0.1.25) "-vf scale=…" quando a saída é menor que a mesa (o FFmpeg reduz; leve para o computador)
        string ArgsEscala()
        {
            int a = Cfg.AlturaSaida; if (a >= A || a <= 0) return "";
            int l = (int)Math.Round(L * (double)a / A / 2) * 2;
            return $"-vf scale={l}:{a}:flags=bicubic ";
        }
        public string ResolucaoSaida => Cfg.AlturaSaida >= A ? $"{L}x{A}" : $"{(int)Math.Round(L * (double)Cfg.AlturaSaida / A / 2) * 2}x{Cfg.AlturaSaida}";
        public static readonly string[] ModosGravarAuto = { "", "live", "camera", "horario" };
        public void Salvar() { try { File.WriteAllText(arquivoCfg, JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true })); } catch (Exception e) { Registro.Erro("gravar saida.json", e); } }

        public void Configurar(int largura, int altura, int qps) { L = largura; A = altura; Qps = qps; }

        // ---------- chaves: tudo o que vai para o registro passa por aqui ----------
        public string Mascarar(string t)
        {
            if (string.IsNullOrEmpty(t)) return t;
            foreach (var d in Cfg.Destinos) { var k = Cofre.Ler("chave:" + d.Id); if (!string.IsNullOrEmpty(k) && k.Length >= 4) t = t.Replace(k, "••••"); }
            return Regex.Replace(t, @"(rtmps?://[^\s'""]+/)[^\s/'""]{8,}", "$1••••");
        }

        // ---------- ligar e desligar ----------
        public string Gravar(bool ligar)
        {
            lock (trava)
            {
                if (ligar == Gravando) return null;
                if (ligar)
                {
                    var erro = GarantirCodificador(); if (erro != null) return erro;
                    Directory.CreateDirectory(Cfg.PastaGravacao);
                    arquivoGravacao = Path.Combine(Cfg.PastaGravacao, "Cast " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".mp4");
                    var r = new Retransmissor(this, "gravacao", "Gravação", "-c copy -bsf:a aac_adtstoasc -f mp4 -movflags +frag_keyframe+empty_moov+default_base_moof \"" + arquivoGravacao + "\"", false);
                    rets["gravacao"] = r; r.Iniciar();
                    Gravando = true; relGrav = Stopwatch.StartNew();
                    Registro.Info("gravando em " + arquivoGravacao);
                }
                else
                {
                    if (rets.TryGetValue("gravacao", out var r)) { r.Parar(); rets.Remove("gravacao"); }
                    Gravando = false; relGrav = null; gravouSozinho = false; Registro.Info("gravação parada");
                    PararCodificadorSeOcioso();
                }
            }
            Mudou?.Invoke(); return null;
        }

        // (0.1.15) gravação à parte de um momento do roteiro (ex.: a homilia, para os cortes do Instagram).
        // Reaproveita o vídeo já codificado para a live/gravação (-c copy): não pesa nada no computador.
        // nome = null para parar. Só grava com a live ou a gravação ligadas.
        public string ParteNome { get; private set; }
        string arquivoParte; Stopwatch relParte;
        public string ArquivoParte => ParteNome != null ? arquivoParte : null;
        public bool GravarMomentos { get => Cfg.GravarMomentos; set { Cfg.GravarMomentos = value; Salvar(); Mudou?.Invoke(); } }
        // (0.1.18) chave antiga (botões, telas velhas): ligar = "live"; desligar só desliga se estava em "live"
        public bool GravarComLive { get => Cfg.GravarAuto == "live"; set { if (value) GravarAuto = "live"; else if (Cfg.GravarAuto == "live") GravarAuto = ""; } }
        public string GravarAuto
        {
            get => Cfg.GravarAuto ?? "";
            set { Cfg.GravarAuto = ModosGravarAuto.Contains(value ?? "") ? value ?? "" : ""; Cfg.GravarComLive = Cfg.GravarAuto == "live"; Salvar(); Mudou?.Invoke(); }
        }
        public int GravarAntesMin { get => Cfg.GravarAntesMin; set { Cfg.GravarAntesMin = Math.Clamp(value, 0, 60); Salvar(); Mudou?.Invoke(); } }
        // a gravação foi ligada sozinha (com a live, pela câmera ou pelo horário): para junto com a live, como a opção 1
        bool gravouSozinho;
        public bool GravandoSozinho => Gravando && gravouSozinho;
        public string GravarSozinho(string motivo)
        {
            if (Gravando) return null;
            var e = Gravar(true);
            if (e == null) { gravouSozinho = true; Registro.Info("gravação ligada sozinha: " + motivo); Mudou?.Invoke(); }
            else Registro.Info($"não deu para gravar sozinho ({motivo}): {e}");
            return e;
        }
        public string GravarParte(string nome)
        {
            lock (trava)
            {
                if (rets.TryGetValue("parte", out var velho))
                {
                    velho.Parar(); rets.Remove("parte");
                    Registro.Info($"gravação do momento \"{ParteNome}\" parada ({relParte?.Elapsed:hh\\:mm\\:ss}): {arquivoParte}");
                    ParteNome = null; relParte = null;
                }
                // (0.1.23) grava o momento mesmo sem live nem gravação (ex.: plano B pelo OBS): liga o codificador só para ele
                string erroCod = nome != null ? GarantirCodificador() : null;
                if (erroCod != null) { Registro.Info("não deu para gravar o momento à parte: " + erroCod); Mudou?.Invoke(); return erroCod; }
                if (nome != null && codRodando)
                {
                    var pasta = Path.Combine(Cfg.PastaGravacao, "Momentos");
                    Directory.CreateDirectory(pasta);
                    var limpo = string.Concat(nome.Split(Path.GetInvalidFileNameChars())).Trim();
                    if (limpo == "") limpo = "Momento";
                    arquivoParte = Path.Combine(pasta, $"{limpo} {DateTime.Now:yyyy-MM-dd HH}h{DateTime.Now:mm}.mp4");
                    for (int n = 2; File.Exists(arquivoParte); n++) arquivoParte = Path.Combine(pasta, $"{limpo} {DateTime.Now:yyyy-MM-dd HH}h{DateTime.Now:mm} ({n}).mp4");
                    var r = new Retransmissor(this, "parte", "Momento", "-c copy -bsf:a aac_adtstoasc -f mp4 -movflags +frag_keyframe+empty_moov+default_base_moof \"" + arquivoParte + "\"", false);
                    rets["parte"] = r; r.Iniciar();
                    ParteNome = nome; relParte = Stopwatch.StartNew();
                    Registro.Info($"gravando o momento \"{nome}\" à parte em {arquivoParte}");
                }
                else if (nome == null) PararCodificadorSeOcioso();
            }
            Mudou?.Invoke();
            return ParteNome != null ? null : nome == null ? null : "o codificador não ligou";
        }

        public string Transmitir(bool ligar)
        {
            lock (trava)
            {
                if (ligar == AoVivo) return null;
                if (ligar)
                {
                    var ativos = Cfg.Destinos.Where(d => d.Ligado).ToList();
                    if (ativos.Count == 0) return "Nenhum destino ligado. Ligue YouTube, Facebook ou Instagram em Ajustes › Transmissão.";
                    var semChave = ativos.Where(d => !Cofre.Tem("chave:" + d.Id) || string.IsNullOrWhiteSpace(d.Servidor)).Select(d => d.Nome).ToList();
                    if (semChave.Count > 0) return "Falta o servidor ou a chave de: " + string.Join(", ", semChave) + " (Ajustes › Transmissão).";
                    var erro = GarantirCodificador(); if (erro != null) return erro;
                    foreach (var d in ativos)
                    {
                        var url = d.Servidor.TrimEnd('/') + "/" + Cofre.Ler("chave:" + d.Id);
                        var r = new Retransmissor(this, d.Id, d.Nome, "-c copy -bsf:a aac_adtstoasc -f flv -flvflags no_duration_filesize \"" + url + "\"", true);
                        rets[d.Id] = r; r.Iniciar();
                    }
                    AoVivo = true; relAr = Stopwatch.StartNew();
                    Registro.Info("transmissão iniciada: " + string.Join(", ", ativos.Select(d => d.Nome)));
                }
                else
                {
                    foreach (var k in rets.Keys.Where(k => k != "gravacao" && k != "parte").ToList()) { rets[k].Parar(); rets.Remove(k); }   // (0.1.23) o momento à parte segue gravando
                    if (!rets.ContainsKey("parte")) { ParteNome = null; relParte = null; }
                    AoVivo = false; relAr = null; Registro.Info("transmissão encerrada");
                    PararCodificadorSeOcioso();
                }
            }
            // (0.1.18) "Gravar junto com a transmissão": liga com a live; para com ela só se foi ligada por ela
            // (0.1.19) a gravação ligada pela 1ª câmera ou pelo horário também para com a live
            if (ligar && Cfg.GravarAuto == "live" && !Gravando) GravarSozinho("junto com a transmissão");
            else if (!ligar && gravouSozinho && Gravando) { Registro.Info("gravação automática parada junto com a transmissão"); Gravar(false); }
            Mudou?.Invoke(); return null;
        }

        // ---------- codificador ----------
        string GarantirCodificador()
        {
            if (codRodando) return null;
            if (!File.Exists(Ffmpeg)) return "FFmpeg não encontrado na pasta do programa (ffmpeg\\ffmpeg.exe).";
            var c = EscolherCodificador();
            if (c == null) return "Nenhum codificador de vídeo funcionou neste computador.";
            CodUsado = c; ErroCod = ""; ultimaLinhaCod = null; QuadrosEnviados = QuadrosPerdidos = 0;
            int tam = L * A * 3 / 2;
            yuvPronto = new byte[tam]; yuvTrab = new byte[tam]; temQuadro = false;
            var nomeCano = $"castaudio_{Environment.ProcessId}_{Interlocked.Increment(ref nCano)}";
            canoAudio = new NamedPipeServerStream(nomeCano, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 16);
            Interlocked.Exchange(ref audioPular, 0);
            var args = $"-hide_banner -loglevel warning -stats_period 1 -stats " +
                       // (0.1.35, item 36) folga em cada entrada, como o OBS: um soluço numa não trava a outra
                       $"-thread_queue_size 16 -f rawvideo -pix_fmt yuv420p -video_size {L}x{A} -framerate {Qps} -i pipe:0 " +
                       $"-thread_queue_size 1024 -f f32le -ar {Som.Taxa} -ac 2 -i \\\\.\\pipe\\{nomeCano} " +
                       $"-map 0:v -map 1:a {ArgsEscala()}{ArgsVideo(c, Cfg.Kbps)} -g {Qps * 2} -keyint_min {Qps * 2} " +
                       $"-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv " +
                       $"-c:a aac -b:a {Cfg.KbpsAudio}k -ar 48000 -bsf:v h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0,dump_extra -f mpegts -flush_packets 1 pipe:1";
            cod = new Process { StartInfo = new ProcessStartInfo(FfmpegDe(c), args) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
            cod.Start();
            try { cod.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            codRodando = true;
            Registro.Info($"codificador: {c} {Cfg.Kbps} kbps {ResolucaoSaida} {Qps} q/s" + (FfmpegDe(c) != Ffmpeg ? " (FFmpeg compatível)" : ""));
            relogioCod = Stopwatch.StartNew();
            escritor = new Thread(Escrever) { IsBackground = true, Name = "cod escrita", Priority = ThreadPriority.AboveNormal }; escritor.Start();
            escritorAudio = new Thread(EscreverAudio) { IsBackground = true, Name = "cod audio", Priority = ThreadPriority.AboveNormal }; escritorAudio.Start();
            leitor = new Thread(Distribuir) { IsBackground = true, Name = "cod leitura" }; leitor.Start();
            var codAgora = cod; VelocidadeCod = 1;
            erros = new Thread(() => LerErros(codAgora.StandardError)) { IsBackground = true, Name = "cod erros" }; erros.Start();
            // se o codificador não aguenta nem abrir, avisa agora (e não finge que está gravando)
            if (cod.WaitForExit(700))
            {
                codRodando = false; Thread.Sleep(100); try { canoAudio.Dispose(); } catch { }
                return "O codificador não abriu: " + (ultimaLinhaCod ?? "erro desconhecido") + " (detalhes no registro)";
            }
            return null;
        }

        internal static string ArgsVideo(string c, int k) => c switch
        {
            "h264_mf" => $"-c:v h264_mf -rate_control cbr -scenario live_streaming -b:v {k}k",
            "libopenh264" => $"-c:v libopenh264 -rc_mode bitrate -b:v {k}k -allow_skip_frames 0",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -look_ahead 0 -b:v {k}k -maxrate {k}k",
            "h264_nvenc" => $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -b:v {k}k",
            "h264_amf" => $"-c:v h264_amf -usage lowlatency -rc cbr -b:v {k}k",
            _ => $"-c:v {c} -b:v {k}k"
        };

        // "auto": a placa de vídeo primeiro (Intel, NVIDIA, AMD), depois o OpenH264, e o do Windows só em último caso. Testa uma vez e guarda.
        // (0.1.21) O do Windows (h264_mf) estragava o som da live: na Missa de 22/11/2026 o som saía "fritando", dobrado e com o tom
        // mudando (o YouTube esticava o som para acompanhar o vídeo); só trocando para o OpenH264 ficou limpo. Quem já tinha o h264_mf
        // guardado pelo automático passa a escolher de novo.
        public static readonly string[] OrdemCodificadores = { "h264_qsv", "h264_nvenc", "h264_amf", "libopenh264", "h264_mf" };
        string EscolherCodificador()
        {
            if (Cfg.Codificador != "auto")
            {
                // (MAT-0038) NVIDIA escolhida à mão: descobre se ela vai pelo FFmpeg compatível
                if (Cfg.Codificador == "h264_nvenc" && FfmpegCompat.Tem && !NvencCompat) Testar("h264_nvenc");
                return Cfg.Codificador;
            }
            if (Cfg.CodificadorDetectado == "h264_mf") { Registro.Info("codificador: o do Windows estava guardado; escolhendo de novo (0.1.21)"); Cfg.CodificadorDetectado = null; }
            if (!string.IsNullOrEmpty(Cfg.CodificadorDetectado) && Testar(Cfg.CodificadorDetectado)) return Cfg.CodificadorDetectado;
            foreach (var c in OrdemCodificadores)
                if (Testar(c)) { Cfg.CodificadorDetectado = c; Salvar(); Registro.Info("codificador escolhido: " + c); return c; }
            return null;
        }
        // (0.1.23) por que um codificador não funcionou (ex.: NVIDIA com driver antigo para este FFmpeg) — vai para o registro e para o Ajustes
        public static readonly ConcurrentDictionary<string, string> MotivoFalha = new ConcurrentDictionary<string, string>();
        // (MAT-0038) a NVIDIA foi recusada pelo FFmpeg do Cast por versão do driver / está indo pelo FFmpeg compatível
        public static volatile bool NvencPorDriver, NvencCompat;
        // o FFmpeg que abre o codificador: o compatível só para a NVIDIA, quando foi ele que funcionou
        static string FfmpegDe(string c) => c == "h264_nvenc" && NvencCompat && FfmpegCompat.Tem ? FfmpegCompat.Exe : Ffmpeg;
        // (13/12/2026) para quem grava fora da live (versão em pé, cortes, capa, homilias da nuvem): o mesmo FFmpeg que abre a
        // NVIDIA na live. Na igreja (GTX 1050 Ti, driver 582) o do Cast pede driver 610 e a versão em pé falhava sempre;
        // depois de reabrir o Cast ninguém tinha testado ainda, então testa aqui uma vez.
        static volatile bool compatTestado;
        public static string FfmpegPara(string c)
        {
            if (c == "h264_nvenc" && FfmpegCompat.Tem && !NvencCompat && !compatTestado) { compatTestado = true; Testar(c); }
            return FfmpegDe(c);
        }
        static bool TestarCom(string exe, string c, out string linha)
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"-hide_banner -loglevel error -f lavfi -i color=size=640x360:rate=30 -t 0.5 {ArgsVideo(c, 1000)} -f null -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
            var err = p.StandardError.ReadToEnd();
            bool ok = p.WaitForExit(8000) && p.ExitCode == 0;
            linha = ok ? "" : err.Split('\n').Select(l => Regex.Replace(l, @"^\[[^\]]*\]\s*", "").Trim()).FirstOrDefault(l => l.Length > 0) ?? "não abriu";
            return ok;
        }
        public static bool Testar(string c)
        {
            try
            {
                bool ok = TestarCom(Ffmpeg, c, out var linha);
                if (c == "h264_nvenc")
                {
                    NvencCompat = false;
                    if (ok) NvencPorDriver = false;
                    else if (linha.Contains("API version") || linha.Contains("Driver does not support"))
                    {
                        NvencPorDriver = true;
                        if (FfmpegCompat.Tem)
                        {
                            if (TestarCom(FfmpegCompat.Exe, c, out var l2)) { ok = true; NvencCompat = true; Registro.Info("NVIDIA: usando o FFmpeg compatível (o do Cast pede driver mais novo)"); }
                            else Registro.Info("NVIDIA: o FFmpeg compatível também não abriu: " + l2);
                        }
                    }
                }
                if (ok) MotivoFalha.TryRemove(c, out _);
                else
                {
                    var placa = c == "h264_nvenc" ? FfmpegCompat.PlacaNvidia() : null;
                    var motivo = linha.Contains("nvcuda") || linha.Contains("No NVENC capable") || linha.Contains("No capable devices") ? "não há placa NVIDIA neste computador"
                               : (linha.Contains("API version") || linha.Contains("Driver does not support")) && placa?.Antiga == true
                                   ? (FfmpegCompat.Tem ? $"a {placa.Nome} não abriu nem com o codificador compatível (detalhes no registro)"
                                                       : $"a {placa.Nome} já está no último driver da NVIDIA ({placa.Driver}) e este FFmpeg pede o 610 — baixe o codificador compatível aqui no Ajustes")
                               : linha.Contains("API version") || linha.Contains("Driver does not support") ? "o driver da NVIDIA está velho para este FFmpeg — atualize o driver (o OBS usa o dele e funciona)"
                               : linha;
                    if (!MotivoFalha.TryGetValue(c, out var antes) || antes != motivo) Registro.Info($"codificador {c} não funcionou: {linha}");
                    MotivoFalha[c] = motivo;
                }
                return ok;
            }
            catch { return false; }
        }

        // ---------- (0.1.23) qualidade automática ----------
        // Missa de 29/11/2026: 1080p a 6000 kbps no OpenH264 (processador) e o YouTube recebendo só 2655 kbps → som esticado,
        // grave e "fritando". Com 2500 kbps ficou limpo. A troca reinicia o codificador e reconecta os destinos (~3 s sem
        // sinal: a live continua; a gravação segue num arquivo novo).
        public static readonly int[] Degraus = { 8000, 6000, 4500, 3500, 2500, 1800 };
        public double VelocidadeCod { get; private set; } = 1;      // "speed=" do FFmpeg (1 = tempo real)
        int geracao;                                                 // muda a cada (re)início do codificador
        public string TrocarKbps(int kbps, string motivo)
        {
            lock (trava)
            {
                kbps = Math.Clamp(kbps, 1000, 12000);
                if (kbps == Cfg.Kbps && codRodando) return null;
                Cfg.Kbps = kbps; Salvar();
                if (!codRodando) return null;
                Registro.Info($"qualidade: {kbps} kbps ({motivo}) — reiniciando o codificador");
                return Reiniciar();
            }
        }
        // (0.1.25) troca a resolução de saída; com a live/gravação no ar reinicia o codificador (~3 s), como a troca de kbps
        public string TrocarAltura(int altura, string motivo)
        {
            lock (trava)
            {
                altura = altura == 720 ? 720 : 1080;
                if (altura == Cfg.AlturaSaida) return null;
                Cfg.AlturaSaida = altura; Salvar();
                if (!codRodando) { Mudou?.Invoke(); return null; }
                Registro.Info($"resolução: {ResolucaoSaida} ({motivo}) — reiniciando o codificador");
                return Reiniciar();
            }
        }
        // (0.1.40, taxa dinâmica) quantas vezes a internet apertou nos destinos de rede (soma; zera quando o codificador
        // reinicia) e se algum está descartando vídeo agora
        public (int apertos, bool descartando) Rede()
        {
            lock (trava)
            {
                int a = 0; bool d = false;
                foreach (var r in rets.Values) if (r.Rede) { a += r.Apertos; d |= r.Descartando; }
                return (a, d);
            }
        }
        string Reiniciar()
        {
            {
                codRodando = false; Interlocked.Increment(ref geracao);
                var velho = cod; var canoVelho = canoAudio;
                try { velho.StandardInput.Close(); } catch { }
                try { canoVelho?.Dispose(); } catch { }
                Task.Run(() => { try { if (!velho.WaitForExit(3000)) velho.Kill(); } catch { } });
                var erro = GarantirCodificador();
                // cada destino: o velho fecha direito (o arquivo termina inteiro) e um novo abre com o fluxo novo
                foreach (var kv in rets.ToList())
                {
                    string novos = kv.Value.Args;
                    if (kv.Key == "gravacao")
                    {
                        arquivoGravacao = Path.Combine(Cfg.PastaGravacao, "Cast " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".mp4");
                        novos = "-c copy -bsf:a aac_adtstoasc -f mp4 -movflags +frag_keyframe+empty_moov+default_base_moof \"" + arquivoGravacao + "\"";
                    }
                    else if (kv.Key == "parte" && arquivoParte != null)
                    {
                        arquivoParte = Path.Combine(Path.GetDirectoryName(arquivoParte), Path.GetFileNameWithoutExtension(arquivoParte) + " (continuação).mp4");
                        novos = "-c copy -bsf:a aac_adtstoasc -f mp4 -movflags +frag_keyframe+empty_moov+default_base_moof \"" + arquivoParte + "\"";
                    }
                    kv.Value.Parar();
                    var r = new Retransmissor(this, kv.Key, kv.Value.Nome, novos, kv.Value.Rede); rets[kv.Key] = r; r.Iniciar();
                    Registro.Info($"destino {kv.Value.Nome}: recomeçando com o codificador novo");
                }
                Mudou?.Invoke();
                return erro;
            }
        }

        void PararCodificadorSeOcioso()
        {
            if (AoVivo || Gravando || ParteNome != null || !codRodando) return;
            codRodando = false;
            try { cod.StandardInput.Close(); } catch { }
            try { canoAudio?.Dispose(); } catch { }
            Task.Run(() => { try { if (!cod.WaitForExit(4000)) cod.Kill(); } catch { } });
            Registro.Info($"codificador parado ({QuadrosEnviados} quadros, {QuadrosPerdidos} perdidos)");
        }

        // chamado pela mesa a cada quadro: converte para YUV 4:2:0 (só quando há saída ligada)
        public void Receber(Imagem pg)
        {
            if (!codRodando || pg.L != L || pg.A != A) return;
            Desenho.ParaYuv420(pg, yuvTrab);
            lock (trava) { (yuvPronto, yuvTrab) = (yuvTrab, yuvPronto); temQuadro = true; }
        }

        // entrega ao FFmpeg no ritmo exato (repete o último quadro se a mesa atrasar: o tempo do vídeo não escorrega)
        void Escrever()
        {
            var rel = relogioCod; double intervalo = 1000.0 / Qps; long n = 0; int g = geracao;
            var saida = cod.StandardInput.BaseStream; var buf = new byte[yuvPronto.Length];
            while (codRodando && g == geracao)
            {
                double alvo = n * intervalo, agora = rel.Elapsed.TotalMilliseconds;
                if (agora < alvo) { Thread.Sleep(Math.Max(0, (int)(alvo - agora) - 1)); continue; }
                // (0.1.35, item 36) atraso de até 1 s: alcança mandando o último quadro de novo, sem pular nada (o som segue inteiro);
                // antes pulava a partir de 4 quadros (~130 ms) e pulava o som junto: cada soluço do processador virava um buraco no som
                if (agora - alvo > 1000) { long pular = (long)((agora - alvo) / intervalo) - 1; n += pular; Interlocked.Add(ref audioPular, pular * Som.Taxa / Qps); if (agora > 3000) QuadrosPerdidos += pular; }   // nos 3 s iniciais o codificador ainda está abrindo
                if (temQuadro) lock (trava) Buffer.BlockCopy(yuvPronto, 0, buf, 0, buf.Length);
                try { saida.Write(buf, 0, buf.Length); QuadrosEnviados++; }
                catch (Exception e) { if (codRodando && g == geracao) { ErroCod = "o codificador parou"; Registro.Erro("escrever no codificador", e); } break; }
                n++;
            }
        }

        Stopwatch relogioCod; volatile string ultimaLinhaCod;

        // ---------- (0.1.37) vigia do som da transmissão ----------
        // Missa de 20/12/2026: o som sumiu da live e não voltou. Se o som parar de ir para o codificador por 5 s (o fio do
        // áudio fechou, travou ou nem abriu), reinicia o codificador como na troca de kbps (~3 s; os destinos reconectam).
        long ultAudio; DateTime proxVigia;
        public int ReiniciosDoSom { get; private set; }
        public string Vigiar()
        {
            if (!codRodando || relogioCod == null || relogioCod.ElapsedMilliseconds < 20000) return null;
            bool morto = escritorAudio == null || !escritorAudio.IsAlive;
            long parado = Environment.TickCount64 - ultAudio;
            if (!morto && parado < 5000) return null;
            if (DateTime.Now < proxVigia) return null;
            proxVigia = DateTime.Now.AddSeconds(60);
            var motivo = morto ? "o fio do som para o codificador fechou" : $"o som ficou {parado / 1000} s sem ir para o codificador";
            Registro.Info($"som da transmissão: {motivo} — reiniciando o codificador");
            string erro;
            lock (trava) { if (!codRodando) return null; erro = Reiniciar(); }
            ReiniciosDoSom++;
            return erro == null ? $"🔊 O som tinha parado de ir para a transmissão ({motivo}). O Cast reiniciou o codificador sozinho (~3 s)."
                                : "⚠ O som parou de ir para a transmissão e o codificador não reabriu: " + erro;
        }

        // áudio no mesmo relógio do vídeo: blocos de 10 ms; se a entrada atrasa, completa com silêncio
        void EscreverAudio()
        {
            const int bloco = Som.Taxa / 100;
            var amostras = new float[bloco * 2]; var bytes = new byte[bloco * 8];
            var cano = canoAudio; var rel = relogioCod; int g = geracao;
            ultAudio = Environment.TickCount64;
            try { if (!cano.WaitForConnectionAsync().Wait(15000)) { Registro.Info("o codificador não abriu o áudio"); return; } }
            catch (Exception e) { if (codRodando && g == geracao) Registro.Erro("cano de áudio", e); return; }
            Som?.Esvaziar(); ultAudio = Environment.TickCount64;
            long n = 0;
            while (codRodando && g == geracao)
            {
                long pular = Interlocked.Exchange(ref audioPular, 0);
                if (pular > 0) n += pular / bloco;
                double alvo = n * 10.0, agora = rel.Elapsed.TotalMilliseconds;
                if (agora < alvo) { Thread.Sleep(Math.Max(1, (int)(alvo - agora))); continue; }
                if (Som != null) Som.Ler(amostras, bloco); else Array.Clear(amostras, 0, amostras.Length);
                Buffer.BlockCopy(amostras, 0, bytes, 0, bytes.Length);
                try { cano.Write(bytes, 0, bytes.Length); ultAudio = Environment.TickCount64; }
                catch (Exception e) { if (codRodando && g == geracao) Registro.Erro("escrever áudio", e); break; }
                n++;
            }
        }

        // lê o MPEG-TS do codificador e entrega a cada retransmissor
        void Distribuir()
        {
            var ent = cod.StandardOutput.BaseStream; var buf = new byte[188 * 350]; int g = geracao, sobra = 0;
            while (true)
            {
                int n;
                try { n = ent.Read(buf, sobra, buf.Length - sobra); } catch { break; }
                if (n <= 0) break;
                // (0.1.35, item 36) entrega só pacotes TS inteiros (188 bytes, começando em 0x47): o retransmissor precisa
                // separar vídeo de som quando a rede apertar
                int total = sobra + n, ini = 0;
                while (ini < total && !(buf[ini] == 0x47 && (ini + 188 >= total || buf[ini + 188] == 0x47))) ini++;
                int inteiro = ini + (total - ini) / 188 * 188;
                if (inteiro > ini)
                {
                    if (ini > 0) Buffer.BlockCopy(buf, ini, buf, 0, inteiro - ini);
                    Retransmissor[] lista; lock (trava) { if (g != geracao) break; lista = rets.Values.ToArray(); }   // (0.1.23) sobra do codificador velho não vai para os destinos novos
                    foreach (var r in lista) r.Enviar(buf, inteiro - ini);
                }
                sobra = total - inteiro;
                if (sobra > 0) Buffer.BlockCopy(buf, inteiro, buf, 0, sobra);
            }
            if (codRodando && g == geracao) { ErroCod = "o codificador fechou sozinho"; Registro.Info("codificador fechou sozinho"); Mudou?.Invoke(); }
        }

        void LerErros(StreamReader r)
        {
            string linha;
            int g = geracao;
            while ((linha = r.ReadLine()) != null)
            {
                if (linha.StartsWith("frame="))
                {
                    // (0.1.23) "speed=0.93x": abaixo de 1 o codificador não está dando conta do tempo real
                    var m = Regex.Match(linha, @"speed=\s*([0-9.]+)x");
                    if (m.Success && g == geracao && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) VelocidadeCod = v;
                    continue;
                }
                if (linha.Trim().Length > 0) { ultimaLinhaCod = Mascarar(linha); Registro.Info("ffmpeg: " + ultimaLinhaCod); }
            }
        }

        public object Estado()
        {
            lock (trava)
            {
                return new
                {
                    tipo = "transmissao",
                    aoVivo = AoVivo, gravando = Gravando,
                    tempoAr = relAr == null ? "" : relAr.Elapsed.ToString(@"hh\:mm\:ss"),
                    tempoGrav = relGrav == null ? "" : relGrav.Elapsed.ToString(@"hh\:mm\:ss"),
                    codificador = CodUsado, kbps = Cfg.Kbps, perdidos = QuadrosPerdidos, erro = ErroCod,
                    arquivo = Gravando ? Path.GetFileName(arquivoGravacao) : "",
                    destinos = Cfg.Destinos.Select(d => new
                    {
                        id = d.Id, nome = d.Nome, tipo = d.Tipo, ligado = d.Ligado,
                        estado = rets.TryGetValue(d.Id, out var r) ? r.Estado : (d.Ligado ? "pronto" : "desligado"),
                        kbps = rets.TryGetValue(d.Id, out var r2) ? r2.Kbps : 0,
                        quedas = rets.TryGetValue(d.Id, out var r3) ? r3.Quedas : 0
                    }),
                    gravacao = rets.TryGetValue("gravacao", out var g) ? g.Estado : "",
                    parte = ParteNome ?? "", tempoParte = relParte == null ? "" : relParte.Elapsed.ToString(@"hh\:mm\:ss"),
                    arquivoParte = ParteNome != null ? Path.GetFileName(arquivoParte) : "", gravarMomentos = Cfg.GravarMomentos, momentosPeloTelao = Cfg.MomentosPeloTelao, gravarComLive = Cfg.GravarAuto == "live", gravarAuto = Cfg.GravarAuto ?? "", gravarAntes = Cfg.GravarAntesMin, gravandoSozinho = Gravando && gravouSozinho, fazerEmPe = Cfg.FazerEmPe, vertical = Vertical.Estado, ocupado = Vertical.Rodando || Cortes.Rodando, nuvemCortes = Nuvem.Homilias.Estado, nuvemRodando = Nuvem.Homilias.Rodando
                };
            }
        }

        public void Dispose()
        {
            Transmitir(false); Gravar(false);
        }

        // ---------- um destino ----------
        sealed class Retransmissor
        {
            readonly Transmissor t; readonly string id, nome; string argsSaida; readonly bool rede;
            public string Args => argsSaida; public string Nome => nome; public bool Rede => rede;   // (0.1.23) para recomeçar igual
            Process p; readonly BlockingCollection<byte[]> fila = new BlockingCollection<byte[]>(600);
            volatile bool ativo; public string Estado = "conectando"; public int Kbps, Quedas;
            long bytes, atrasoEm = -10000; readonly Stopwatch relKbps = Stopwatch.StartNew();

            public Retransmissor(Transmissor t, string id, string nome, string argsSaida, bool rede) { this.t = t; this.id = id; this.nome = nome; this.argsSaida = argsSaida; this.rede = rede; }

            public void Iniciar() { ativo = true; new Thread(Laco) { IsBackground = true, Name = "destino " + nome }.Start(); }
            public void Parar() { ativo = false; fila.CompleteAdding(); try { p?.StandardInput.Close(); } catch { } Estado = "parado"; }

            // (0.1.35, item 36) quando a internet aperta, joga fora só VÍDEO (como o OBS), nunca som: com mais de ~2 s na fila,
            // descarta os pacotes do vídeo (PID 0x100) e volta no próximo quadro-chave, quando a fila baixou. Som (0x101),
            // tabelas (PAT/PMT) e o resto seguem. Antes a fila cheia (~1 min!) era jogada fora inteira, som junto.
            const int PidVideo = 0x100;
            long naFila; volatile bool descartandoVideo; long videoDescartado;
            public int Apertos; public bool Descartando => descartandoVideo;   // (0.1.40) para a taxa dinâmica
            public void Enviar(byte[] buf, int n)
            {
                if (!ativo || fila.IsAddingCompleted) return;
                long limite = (long)(t.Cfg.Kbps + t.Cfg.KbpsAudio) * 1000 / 8 * 2;   // ~2 s de transmissão
                long agora = Interlocked.Read(ref naFila);
                if (!descartandoVideo && agora > limite)
                {
                    descartandoVideo = true; videoDescartado = 0; Apertos++;
                    Estado = "atrasado: a internet não está dando conta"; atrasoEm = Environment.TickCount64;
                    Registro.Info($"destino {nome}: internet apertou ({agora / 1024} KB na fila), descartando vídeo até aliviar; o som segue");
                }
                byte[] c;
                if (descartandoVideo) { c = SemVideo(buf, n, agora < limite / 4); atrasoEm = Environment.TickCount64; }
                else { c = new byte[n]; Buffer.BlockCopy(buf, 0, c, 0, n); }
                if (c.Length == 0) return;
                // último recurso (só som e ainda assim cheia): tira o mais antigo
                while (!fila.TryAdd(c)) { if (fila.TryTake(out var velho)) Interlocked.Add(ref naFila, -velho.Length); else return; }
                Interlocked.Add(ref naFila, c.Length);
            }

            byte[] SemVideo(byte[] buf, int n, bool podeVoltar)
            {
                var r = new byte[n]; int k = 0;
                for (int i = 0; i + 188 <= n; i += 188)
                {
                    int pid = ((buf[i + 1] & 0x1F) << 8) | buf[i + 2];
                    if (pid == PidVideo && descartandoVideo)
                    {
                        // início de quadro-chave: payload_unit_start + campo de adaptação com random_access_indicator
                        bool chave = (buf[i + 1] & 0x40) != 0 && (buf[i + 3] & 0x20) != 0 && buf[i + 4] > 0 && (buf[i + 5] & 0x40) != 0;
                        if (chave && podeVoltar)
                        {
                            descartandoVideo = false;
                            Registro.Info($"destino {nome}: internet aliviou, vídeo de volta (descartados {videoDescartado * 188 / 1024} KB de vídeo, nenhum de som)");
                        }
                        else { videoDescartado++; continue; }
                    }
                    Buffer.BlockCopy(buf, i, r, k, 188); k += 188;
                }
                if (k < n) Array.Resize(ref r, k);
                return r;
            }

            void Laco()
            {
                while (ativo)
                {
                    try
                    {
                        Estado = "conectando"; bytes = 0; relKbps.Restart();
                        p = new Process { StartInfo = new ProcessStartInfo(Ffmpeg, "-hide_banner -loglevel warning -stats_period 2 -stats -f mpegts -i pipe:0 " + argsSaida) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true } };
                        p.Start();
                        var pp = p;
                        new Thread(() => LerErros(pp.StandardError)) { IsBackground = true }.Start();
                        var ent = p.StandardInput.BaseStream;
                        while (ativo && !p.HasExited)
                        {
                            if (!fila.TryTake(out var c, 500)) continue;
                            Interlocked.Add(ref naFila, -c.Length);
                            ent.Write(c, 0, c.Length);
                            bytes += c.Length;
                            if (relKbps.ElapsedMilliseconds >= 2000)
                            {
                                // se o retransmissor está consumindo, a conexão está aberta (o cano trava enquanto ele conecta)
                                Kbps = (int)(bytes * 8 / relKbps.ElapsedMilliseconds); bytes = 0; relKbps.Restart();
                                if (Kbps > 0 && Environment.TickCount64 - atrasoEm > 5000) Estado = rede ? "no ar" : "gravando";
                            }
                        }
                    }
                    catch (Exception e) { if (ativo) Registro.Info($"destino {nome}: {t.Mascarar(e.Message)}"); }
                    if (!ativo) break;
                    Quedas++; Kbps = 0;
                    Estado = rede ? "caiu: reconectando em 3 s" : "parou: reiniciando";
                    Registro.Info($"destino {nome} caiu (queda {Quedas})");
                    t.Mudou?.Invoke();
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    for (int i = 0; i < 30 && ativo; i++) Thread.Sleep(100);
                    while (fila.TryTake(out _)) { }
                    Interlocked.Exchange(ref naFila, 0); descartandoVideo = false;
                }
                try { if (p != null && !p.WaitForExit(5000)) p.Kill(); } catch { }
            }

            void LerErros(StreamReader r)
            {
                string linha;
                while ((linha = r.ReadLine()) != null)
                {
                    if (linha.StartsWith("frame=") || linha.StartsWith("size=")) continue;
                    if (linha.Trim().Length > 0) Registro.Info($"destino {nome}: {t.Mascarar(linha)}");
                }
            }
        }
    }
}
