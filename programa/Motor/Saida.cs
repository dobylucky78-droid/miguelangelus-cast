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
        // (0.1.46) Marca de teste: escreve no rodapé da imagem a versão, a configuração e a hora (para comparar trechos da live depois)
        public bool MarcaTeste { get; set; }
        public string CodificadorDetectado { get; set; }
        public string PastaGravacao { get; set; }
        public bool GravarMomentos { get; set; } = true;   // (0.1.15) grava à parte os momentos marcados (a Homilia vem marcada)
        // (MAT-0037) fora do ar, grava sozinho o momento marcado seguindo o telão do MiguelAngelus (sem operador no Cast)
        public bool MomentosPeloTelao { get; set; }
        // (0.1.42) de onde vem o som dos momentos gravados à parte: "" = a mistura do Cast (a mesma da live) | "wasapi:…" = uma
        // entrada do Windows só para a gravação, nos canais SomMomentosCanais ("1,2" estéreo, "8" mono). Natal de 25/12/2026:
        // a imagem ia para o OBS (a mesa direto nele) e a homilia saiu com o som da mistura do Cast quase mudo (−32 dB).
        // A entrada vira uma 2ª faixa de som no MESMO codificador, no mesmo relógio da imagem: não dessincroniza.
        public string SomMomentos { get; set; } = "";
        public string SomMomentosCanais { get; set; } = "1,2";
        public bool NivelarMomentos { get; set; } = true;   // (0.1.42) momento que terminou baixo é nivelado sozinho depois da Missa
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
        // (0.1.47) há quanto tempo o codificador (re)começou: na partida o FFmpeg mede menos de 1× por uns segundos
        public double SegundosCod => codRodando && relogioCod != null ? relogioCod.Elapsed.TotalSeconds : 0;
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
        // (0.1.42) 2ª faixa de som (só para os momentos): aberta com o codificador quando SomMomentos aponta uma entrada
        NamedPipeServerStream canoAudio2; Thread escritorAudio2; long audioPular2; volatile bool comFaixa2;
        EntradaExtra entMomento; string entMomentoChave;
        public bool MomentoComEntrada => comFaixa2;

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
        string ArgsEscala(string cod = null)
        {
            var filtros = new List<string>();
            int a = Cfg.AlturaSaida;
            if (a < A && a > 0) { int l = (int)Math.Round(L * (double)a / A / 2) * 2; filtros.Add($"scale={l}:{a}:flags=bicubic"); }
            if (Cfg.MarcaTeste)
            {
                int alt = a < A && a > 0 ? a : A;
                string nomeCod = cod switch { "h264_nvenc" => "NVIDIA", "h264_qsv" => "Intel", "h264_amf" => "AMD", "libopenh264" => "processador", _ => cod ?? "" };
                string versao = typeof(SaidaCfg).Assembly.GetName().Version?.ToString(3) ?? "";
                int fs = Math.Max(16, alt / 26);
                filtros.Add($"drawtext=fontfile='C\\:/Windows/Fonts/arialbd.ttf':text='TESTE {versao}  {alt}p {Cfg.Kbps} kbps {nomeCod}  %{{localtime\\:%H\\\\\\:%M\\\\\\:%S}}'" +
                            $":x=20:y=h-th-20:fontsize={fs}:fontcolor=yellow:box=1:boxcolor=black@0.6:boxborderw=8");
                // (0.1.48) 2ª linha com o som (ganho, nivelar, acabamento, pico), relida do arquivo a cada quadro: na Missa
                // de 27/12 o ganho mudou 4 vezes e isso não aparecia na live para comparar depois
                if (PrepararMarcaSom() is string arq)
                    filtros.Add($"drawtext=fontfile='C\\:/Windows/Fonts/arial.ttf':textfile='{arq}':reload=1" +
                                $":x=20:y=h-th-{20 + fs * 2}:fontsize={Math.Max(14, fs * 3 / 4)}:fontcolor=white:box=1:boxcolor=black@0.6:boxborderw=6");
            }
            return filtros.Count == 0 ? "" : "-vf \"" + string.Join(",", filtros) + "\" ";
        }
        // arquivo da 2ª linha da marca: numa pasta sem acento nem espaço (o filtro do FFmpeg é exigente com o caminho)
        static readonly string marcaSomArq = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MiguelAngelusCast", "marca-som.txt");
        static string PrepararMarcaSom()
        {
            try
            {
                if (marcaSomArq.Any(ch => ch > 127 || ch == ' ' || ch == '\'')) return null;
                Directory.CreateDirectory(Path.GetDirectoryName(marcaSomArq));
                if (!File.Exists(marcaSomArq)) File.WriteAllText(marcaSomArq, "som: ...");
                return marcaSomArq.Replace('\\', '/').Replace(":", "\\:");   // como o fontfile: C\:/…
            }
            catch { return null; }
        }
        // chamado pela tela (~1 vez por segundo) com a linha do som; grava num temporário e troca, para o FFmpeg nunca ler pela metade
        static string ultimaMarcaSom = ""; static bool avisouMarcaSom;
        public void AtualizarMarcaSom(string linha)
        {
            if (!Cfg.MarcaTeste || linha == ultimaMarcaSom) return;
            // escreve no lugar (o FFmpeg relê o arquivo a cada quadro e pode estar com ele aberto: aí tenta no próximo segundo)
            try { File.WriteAllText(marcaSomArq, linha); ultimaMarcaSom = linha; }
            catch (Exception e) { if (!avisouMarcaSom) { avisouMarcaSom = true; Registro.Info("marca de teste: não deu para atualizar a linha do som (" + e.Message + ")"); } }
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
                    double media = NivelTotalParte();
                    Registro.Info($"gravação do momento \"{ParteNome}\" parada ({relParte?.Elapsed:hh\\:mm\\:ss}, som médio {Db(media)}): {arquivoParte}");
                    // (0.1.42) terminou baixo (mas não mudo): nivela sozinho depois da Missa, antes da versão em pé e dos cortes
                    if (Cfg.NivelarMomentos && media < LimiteBaixo && media > LimiteMudo && relParte?.Elapsed.TotalSeconds > 20)
                    { paraNivelar.Enqueue(arquivoParte); Registro.Info("o som do momento ficou baixo: vai ser nivelado depois da Missa"); }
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
                    ZerarNivelParte();
                    ParteNome = nome; relParte = Stopwatch.StartNew();
                    Registro.Info($"gravando o momento \"{nome}\" à parte em {arquivoParte}" + (comFaixa2 ? $" (som: {entMomento?.Nome} · canais {Cfg.SomMomentosCanais})" : " (som: a mistura do Cast)"));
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
            // (0.1.42) som dos momentos por uma entrada própria: 2ª faixa de som (a live e a gravação usam só a 1ª)
            AbrirEntradaMomento();
            string nomeCano2 = null;
            if (comFaixa2)
            {
                nomeCano2 = $"castaudio2_{Environment.ProcessId}_{Interlocked.Increment(ref nCano)}";
                canoAudio2 = new NamedPipeServerStream(nomeCano2, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 16);
                Interlocked.Exchange(ref audioPular2, 0);
            }
            string exeCod = FfmpegDe(c);
            var args = $"-hide_banner -loglevel warning -stats_period 1 -stats " +
                       // (0.1.35, item 36) folga em cada entrada, como o OBS: um soluço numa não trava a outra
                       // (0.1.42) só se este FFmpeg aceitar: o do Cast (N-128560, nov/2026) recusa nas entradas e o codificador nem abria
                       $"{Fila(exeCod, 16)}-f rawvideo -pix_fmt yuv420p -video_size {L}x{A} -framerate {Qps} -i pipe:0 " +
                       $"{Fila(exeCod, 1024)}-f f32le -ar {Som.Taxa} -ac 2 -i \\\\.\\pipe\\{nomeCano} " +
                       (comFaixa2 ? $"{Fila(exeCod, 1024)}-f f32le -ar {Som.Taxa} -ac 2 -i \\\\.\\pipe\\{nomeCano2} " : "") +
                       $"-map 0:v -map 1:a {(comFaixa2 ? "-map 2:a " : "")}{ArgsEscala(c)}{ArgsVideo(c, Cfg.Kbps)} -g {Qps * 2} -keyint_min {Qps * 2} " +
                       $"-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv " +
                       $"-c:a aac -b:a {Cfg.KbpsAudio}k -ar 48000 -bsf:v h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0,dump_extra -f mpegts -flush_packets 1 pipe:1";
            cod = new Process { StartInfo = new ProcessStartInfo(exeCod, args) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
            cod.Start();
            try { cod.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            codRodando = true;
            Registro.Info($"codificador: {c} {Cfg.Kbps} kbps {ResolucaoSaida} {Qps} q/s" + (FfmpegDe(c) != Ffmpeg ? " (FFmpeg compatível)" : ""));
            relogioCod = Stopwatch.StartNew();
            escritor = new Thread(Escrever) { IsBackground = true, Name = "cod escrita", Priority = ThreadPriority.AboveNormal }; escritor.Start();
            escritorAudio = new Thread(EscreverAudio) { IsBackground = true, Name = "cod audio", Priority = ThreadPriority.AboveNormal }; escritorAudio.Start();
            if (comFaixa2) { escritorAudio2 = new Thread(EscreverAudio2) { IsBackground = true, Name = "cod audio momentos", Priority = ThreadPriority.AboveNormal }; escritorAudio2.Start(); }
            leitor = new Thread(Distribuir) { IsBackground = true, Name = "cod leitura" }; leitor.Start();
            var codAgora = cod; VelocidadeCod = 1;
            erros = new Thread(() => LerErros(codAgora.StandardError)) { IsBackground = true, Name = "cod erros" }; erros.Start();
            // se o codificador não aguenta nem abrir, avisa agora (e não finge que está gravando)
            if (cod.WaitForExit(700))
            {
                codRodando = false; Thread.Sleep(100); try { canoAudio.Dispose(); } catch { } try { canoAudio2?.Dispose(); } catch { }
                return "O codificador não abriu: " + (ultimaLinhaCod ?? "erro desconhecido") + " (detalhes no registro)";
            }
            return null;
        }

        // (0.1.42) "-thread_queue_size N " se o FFmpeg aceita a opção numa entrada (testado uma vez por executável)
        static readonly ConcurrentDictionary<string, bool> aceitaFila = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static string Fila(string exe, int n) => aceitaFila.GetOrAdd(exe, AceitaFila) ? $"-thread_queue_size {n} " : "";
        static bool AceitaFila(string exe)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, "-hide_banner -loglevel error -thread_queue_size 8 -f lavfi -i anullsrc=r=48000 -t 0.1 -f null -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                p.StandardError.ReadToEnd();
                bool ok = p.WaitForExit(8000) && p.ExitCode == 0;
                if (!ok) Registro.Info("este FFmpeg não aceita -thread_queue_size nas entradas: o codificador abre sem ele (" + Path.GetFileName(Path.GetDirectoryName(exe)) + ")");
                return ok;
            }
            catch { return false; }
        }

        internal static string ArgsVideo(string c, int k) => c switch
        {
            "h264_mf" => $"-c:v h264_mf -rate_control cbr -scenario live_streaming -b:v {k}k",
            "libopenh264" => $"-c:v libopenh264 -rc_mode bitrate -b:v {k}k -allow_skip_frames 0",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -look_ahead 0 -b:v {k}k -maxrate {k}k",
            // (0.1.46) igual ao OBS da igreja (27/12/2026, mesma GTX 1050 Ti): p5 + hq + 2 B-frames + AQ + high. O "ll" trocava
            // qualidade por atraso, o que a live do YouTube não precisa.
            "h264_nvenc" => $"-c:v h264_nvenc -preset p5 -tune hq -rc cbr -b:v {k}k -maxrate {k}k -bufsize {k * 2}k -bf 2 -spatial-aq 1 -profile:v high",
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
        // (0.1.48) 10000 e 12000: na Missa de 27/12 (1080p, NVIDIA) 8000 passou com o processador em ~52% e 0 quadros perdidos
        public static readonly int[] Degraus = { 12000, 10000, 8000, 6000, 4500, 3500, 2500, 1800 };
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
        // (0.1.46) liga/desliga a marca de teste; no ar, reinicia o codificador para ela aparecer/sumir
        public string TrocarMarcaTeste(bool ligada)
        {
            lock (trava)
            {
                Cfg.MarcaTeste = ligada; Salvar();
                Registro.Info("marca de teste " + (ligada ? "LIGADA" : "desligada"));
                if (!codRodando) return null;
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
        // (0.1.46) para o desempenho.csv: soma do que os destinos de rede estão de fato mandando e a maior fila esperando a internet
        public (int kbps, long filaKB) EnvioRede()
        {
            lock (trava)
            {
                int k = 0; long f = 0;
                foreach (var r in rets.Values) if (r.Rede) { k += r.Kbps; f = Math.Max(f, r.NaFila / 1024); }
                return (k, f);
            }
        }
        string Reiniciar()
        {
            {
                codRodando = false; Interlocked.Increment(ref geracao);
                var velho = cod; var canoVelho = canoAudio; var canoVelho2 = canoAudio2; canoAudio2 = null;
                try { velho.StandardInput.Close(); } catch { }
                try { canoVelho?.Dispose(); } catch { }
                try { canoVelho2?.Dispose(); } catch { }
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
            try { canoAudio2?.Dispose(); } catch { } canoAudio2 = null;
            FecharEntradaMomento();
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
                if (agora - alvo > 1000) { long pular = (long)((agora - alvo) / intervalo) - 1; n += pular; Interlocked.Add(ref audioPular, pular * Som.Taxa / Qps); Interlocked.Add(ref audioPular2, pular * Som.Taxa / Qps); if (agora > 3000) QuadrosPerdidos += pular; }   // nos 3 s iniciais o codificador ainda está abrindo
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
                if (!comFaixa2) MedirParte(amostras);
                Buffer.BlockCopy(amostras, 0, bytes, 0, bytes.Length);
                long t0 = Stopwatch.GetTimestamp();
                try { cano.Write(bytes, 0, bytes.Length); ultAudio = Environment.TickCount64; }
                catch (Exception e) { if (codRodando && g == geracao) Registro.Erro("escrever áudio", e); break; }
                // (0.1.46) medir a SAÍDA do som (pedido da medição de 27/12): blocos entregues e quanto a escrita ficou presa
                long esperou = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
                Interlocked.Increment(ref AudioBlocos);
                long m; while (esperou > (m = Interlocked.Read(ref AudioEsperaMaxMs)) && Interlocked.CompareExchange(ref AudioEsperaMaxMs, esperou, m) != m) { }
                n++;
            }
        }
        // (0.1.46) lidos e zerados a cada segundo pelo Fôlego (desempenho.csv): blocos de 10 ms entregues ao codificador e a maior espera na escrita
        public long AudioBlocos, AudioEsperaMaxMs;

        // ---------- (0.1.42) som dos momentos por uma entrada própria (2ª faixa do codificador) ----------
        // Mesmo relógio e mesmos pulos da 1ª faixa: a gravação do momento fica sincronizada como a da mistura.
        void EscreverAudio2()
        {
            const int bloco = Som.Taxa / 100;
            var amostras = new float[bloco * 2]; var bytes = new byte[bloco * 8];
            var cano = canoAudio2; var rel = relogioCod; int g = geracao; var ent = entMomento;
            if (cano == null) return;
            try { if (!cano.WaitForConnectionAsync().Wait(15000)) { Registro.Info("o codificador não abriu o som dos momentos"); return; } }
            catch (Exception e) { if (codRodando && g == geracao) Registro.Erro("cano do som dos momentos", e); return; }
            long n = 0;
            while (codRodando && g == geracao)
            {
                long pular = Interlocked.Exchange(ref audioPular2, 0);
                if (pular > 0) n += pular / bloco;
                double alvo = n * 10.0, agora = rel.Elapsed.TotalMilliseconds;
                if (agora < alvo) { Thread.Sleep(Math.Max(1, (int)(alvo - agora))); continue; }
                if (ent != null) ent.Ler(amostras, bloco); else Array.Clear(amostras, 0, amostras.Length);
                MedirParte(amostras);
                Buffer.BlockCopy(amostras, 0, bytes, 0, bytes.Length);
                try { cano.Write(bytes, 0, bytes.Length); }
                catch (Exception e) { if (codRodando && g == geracao) Registro.Erro("escrever o som dos momentos", e); break; }
                n++;
            }
        }
        // abre (ou mantém) a entrada escolhida; sem entrada escolhida, ou se ela não abriu, os momentos usam a mistura
        void AbrirEntradaMomento()
        {
            var id = Cfg.SomMomentos ?? "";
            if (!id.StartsWith("wasapi:")) { FecharEntradaMomento(); comFaixa2 = false; return; }
            var (e, d) = Canais(Cfg.SomMomentosCanais);
            var chave = id + "|" + e + "," + d;
            if (entMomento != null && entMomentoChave != chave) FecharEntradaMomento();
            if (entMomento == null)
            {
                entMomento = new EntradaExtra(id, e, d); entMomentoChave = chave;
                Registro.Info($"som dos momentos: {entMomento.Nome} canais {Cfg.SomMomentosCanais} ({entMomento.Estado})");
            }
            comFaixa2 = entMomento.Estado == "ok";
            if (!comFaixa2) { Registro.Info("som dos momentos: a entrada não abriu, os momentos usam a mistura do Cast"); FecharEntradaMomento(); }
        }
        void FecharEntradaMomento() { try { entMomento?.Dispose(); } catch { } entMomento = null; entMomentoChave = null; }
        // "1,2" → (0,1); "8" → (7,7)
        static (int, int) Canais(string s)
        {
            var p = (s ?? "").Split(',').Select(x => int.TryParse(x.Trim(), out var v) ? v - 1 : -1).Where(v => v >= 0).ToArray();
            return p.Length == 0 ? (0, 1) : p.Length == 1 ? (p[0], p[0]) : (p[0], p[1]);
        }
        public string EstadoSomMomentos => !(Cfg.SomMomentos ?? "").StartsWith("wasapi:") ? "" : entMomento != null ? entMomento.Nome + " · " + entMomento.Estado : codRodando ? "a entrada não abriu (usando a mistura)" : "abre junto com a gravação do momento";
        // troca a fonte: com o codificador ligado só vale ao religar (não derruba a live por isso)
        public string MudarSomMomentos(string fonte, string canais)
        {
            lock (trava)
            {
                Cfg.SomMomentos = (fonte ?? "").StartsWith("wasapi:") ? fonte : "";
                if (!string.IsNullOrWhiteSpace(canais)) Cfg.SomMomentosCanais = canais.Trim();
                Salvar();
                Registro.Info("som dos momentos: " + (Cfg.SomMomentos == "" ? "a mistura do Cast" : Cfg.SomMomentos + " canais " + Cfg.SomMomentosCanais));
                if (!codRodando) return null;
                if (!AoVivo && !Gravando && ParteNome == null) { PararCodificadorSeOcioso(); return null; }
                return "Vale quando o codificador religar (na próxima gravação ou live). Com a live no ar o Cast não reinicia por isso.";
            }
        }

        // ---------- (0.1.42) medidor do som que vai para o momento + vigia de som baixo/mudo ----------
        const double LimiteBaixo = -30, LimiteMudo = -55;   // dBFS (RMS) — a live fica por volta de −20 com a fala
        readonly object travaNivel = new object();
        double qJanela, qTotal; long nJanela, nTotal; double ultimoNivel = double.NegativeInfinity;
        int janelasBaixas; DateTime proxAvisoNivel;
        void MedirParte(float[] a)
        {
            if (ParteNome == null) return;
            double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * a[i];
            lock (travaNivel) { qJanela += s; nJanela += a.Length; qTotal += s; nTotal += a.Length; }
        }
        void ZerarNivelParte() { lock (travaNivel) { qJanela = qTotal = 0; nJanela = nTotal = 0; ultimoNivel = double.NegativeInfinity; janelasBaixas = 0; proxAvisoNivel = DateTime.Now.AddSeconds(20); } }
        double NivelTotalParte() { lock (travaNivel) return nTotal == 0 ? double.NegativeInfinity : 10 * Math.Log10(Math.Max(1e-12, qTotal / nTotal)); }
        static string Db(double v) => double.IsNegativeInfinity(v) || v < -90 ? "mudo" : v.ToString("0", System.Globalization.CultureInfo.InvariantCulture).Replace("-", "−") + " dB";
        public string NivelParte => ParteNome == null ? "" : Db(ultimoNivel);
        // chamado ~1 vez por segundo: fecha uma janela a cada 20 s e avisa (no máximo a cada 2 min)
        public string VigiarMomento()
        {
            if (ParteNome == null) return null;
            double nivel; bool fechou = false;
            lock (travaNivel)
            {
                if (nJanela < Som.Taxa * 2 * 20) return null;
                nivel = 10 * Math.Log10(Math.Max(1e-12, qJanela / nJanela)); qJanela = 0; nJanela = 0; fechou = true;
                ultimoNivel = nivel;
                janelasBaixas = nivel < LimiteBaixo ? janelasBaixas + 1 : 0;
            }
            if (!fechou || DateTime.Now < proxAvisoNivel) return null;
            string fonte = comFaixa2 ? $"a entrada {entMomento?.Nome}" : "a mistura do Cast";
            if (nivel < LimiteMudo)
            {
                proxAvisoNivel = DateTime.Now.AddMinutes(2);
                Registro.Info($"som do momento \"{ParteNome}\": mudo ({Db(nivel)}) — fonte: {fonte}");
                return $"🔇 A gravação de \"{ParteNome}\" está MUDA ({fonte}). Confira em Ajustes › Som › Som dos momentos gravados (com a imagem indo para o OBS, a mesa pode não estar chegando ao Cast).";
            }
            if (janelasBaixas >= 2)
            {
                proxAvisoNivel = DateTime.Now.AddMinutes(3); janelasBaixas = 0;
                Registro.Info($"som do momento \"{ParteNome}\": baixo ({Db(nivel)}) — fonte: {fonte}");
                return $"🔉 O som da gravação de \"{ParteNome}\" está muito baixo ({Db(nivel)}; o normal fica perto de −20 dB). " +
                       (Cfg.NivelarMomentos ? "Depois da Missa o Cast nivela sozinho, mas confira a fonte" : "Confira a fonte") + " em Ajustes › Som › Som dos momentos gravados.";
            }
            return null;
        }
        // (0.1.42) fila dos momentos que terminaram baixos: o Principal nivela depois da Missa, antes da versão em pé
        readonly ConcurrentQueue<string> paraNivelar = new ConcurrentQueue<string>();
        public string ProximoParaNivelar()
        {
            while (paraNivelar.TryPeek(out var a))
            {
                if (!File.Exists(a)) { paraNivelar.TryDequeue(out _); continue; }
                if (File.GetLastWriteTime(a) > DateTime.Now.AddSeconds(-20)) return null;   // o arquivo ainda está fechando
                paraNivelar.TryDequeue(out _); return a;
            }
            return null;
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
                    arquivoParte = ParteNome != null ? Path.GetFileName(arquivoParte) : "", gravarMomentos = Cfg.GravarMomentos, somMomentos = Cfg.SomMomentos ?? "", somMomentosCanais = Cfg.SomMomentosCanais ?? "1,2", somMomentosEstado = EstadoSomMomentos, nivelarMomentos = Cfg.NivelarMomentos, nivelParte = NivelParte, momentosPeloTelao = Cfg.MomentosPeloTelao, gravarComLive = Cfg.GravarAuto == "live", gravarAuto = Cfg.GravarAuto ?? "", gravarAntes = Cfg.GravarAntesMin, gravandoSozinho = Gravando && gravouSozinho, fazerEmPe = Cfg.FazerEmPe, vertical = Vertical.Estado, ocupado = Vertical.Rodando || Cortes.Rodando, nuvemCortes = Nuvem.Homilias.Estado, nuvemRodando = Nuvem.Homilias.Rodando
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
            // (0.1.42) com a 2ª faixa de som (entrada dos momentos), só o momento à parte usa ela; o resto, a 1ª (a mistura)
            string Mapa() => id == "parte" && t.comFaixa2 ? "-map 0:v:0 -map 0:a:1 " : "-map 0:v:0 -map 0:a:0? ";
            public void Parar() { ativo = false; fila.CompleteAdding(); try { p?.StandardInput.Close(); } catch { } Estado = "parado"; }

            // (0.1.35, item 36) quando a internet aperta, joga fora só VÍDEO (como o OBS), nunca som: com mais de ~2 s na fila,
            // descarta os pacotes do vídeo (PID 0x100) e volta no próximo quadro-chave, quando a fila baixou. Som (0x101),
            // tabelas (PAT/PMT) e o resto seguem. Antes a fila cheia (~1 min!) era jogada fora inteira, som junto.
            const int PidVideo = 0x100;
            long naFila; volatile bool descartandoVideo; long videoDescartado;
            public int Apertos; public bool Descartando => descartandoVideo;   // (0.1.40) para a taxa dinâmica
            public long NaFila => Interlocked.Read(ref naFila);                  // (0.1.46) para o desempenho.csv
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
                        // (0.1.46) Missa de 27/12/2026: a live fritava e a gravação local (o mesmo AAC) soava bem. Ao passar o AAC do
                        // MPEG-TS adiante com "-c copy -bsf:a aac_adtstoasc", o FFmpeg escreve o cabeçalho antes de o filtro ter a
                        // configuração: o FLV do YouTube começava com um cabeçalho de som VAZIO (e só depois o certo) e o MP4 ficava
                        // sem a configuração do AAC (navegador/celular mudos). Agora cada destino codifica o som de novo (AAC, ~1% de
                        // um núcleo): o cabeçalho já sai certo desde o início. O vídeo continua só copiado.
                        var args = argsSaida.Replace("-c copy -bsf:a aac_adtstoasc", $"-c:v copy -c:a aac -b:a {t.Cfg.KbpsAudio}k -ar 48000");
                        p = new Process { StartInfo = new ProcessStartInfo(Ffmpeg, "-hide_banner -loglevel warning -stats_period 2 -stats -f mpegts -i pipe:0 " + Mapa() + args) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true } };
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
