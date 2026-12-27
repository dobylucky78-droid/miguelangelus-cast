// Som da transmissão: captura uma entrada (mesa pela interface USB, via ASIO ou o driver comum do Windows,
// ou o "som do computador"), escolhe os canais, aplica ganho e mudo, mede o nível e entrega 48 kHz estéreo
// para o codificador. Os nomes das entradas seguem o perfil da mesa (Perfis.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MiguelAngelusCast.Motor
{
    public sealed class SomCfg
    {
        public string Dispositivo { get; set; } = "";    // wasapi:<id> | loop:<id> | asio:<nome> | "" (sem som)
        public int[] Canais { get; set; } = { 1, 2 };     // 1 canal = mono (vai para os dois lados); 2 = estéreo
        public double GanhoDb { get; set; } = 0;
        public string Perfil { get; set; } = "generico";
        public string MesaIp { get; set; } = "";
        public bool Nivelar { get; set; } = true;          // nivelador automático (o limitador fica sempre ligado)
        public double AlvoLufs { get; set; } = -16;
        public int AtrasoMs { get; set; } = 0;              // atraso do som para alinhar com a imagem
        public bool AbaixarComVideo { get; set; } = true;   // vídeo tocando com som: abaixa o som da mesa
        public double AbaixarDb { get; set; } = -20;        // quanto abaixa (−90 = some)
        public double VolumeVideoDb { get; set; } = 0;      // volume do som dos vídeos
        // (0.1.22) volume automático da aux da live na mesa (AuxLive.cs): "desligado" | "simular" | "automatico"
        public string AuxLiveModo { get; set; } = "desligado";
        public int AuxLive { get; set; } = 0;               // 1-based; 0 = o Cast sugere (nome LIVE/TRANSMISSÃO ou a aux que sai no USB)
        public double AuxLiveAlvoDb { get; set; } = -12;    // pico desejado do som que chega da mesa (dBFS)
        public double AuxLiveLimiteDb { get; set; } = 10;
        // (0.1.30, MAT-0040) o automático SOBE no máximo isto acima do ponto de partida (baixar continua até o Limite).
        // Missa de 06/12/2026: subia até +10 dB nos trechos baixos e, quando o coral entrava, o som estourava (fritando).
        public double AuxLiveSobeMaxDb { get; set; } = 4;
        // (0.1.22) acabamento no Cast (Acabamento.cs): corte de graves, equalização automática lenta, compressor suave
        public bool Acabamento { get; set; } = false;
        public bool AcabGraves { get; set; } = true;
        public bool AcabEq { get; set; } = true;
        public bool AcabComp { get; set; } = true;
        // (0.1.22) mistura canal a canal só na aux da live (AuxMistura.cs): "desligado" | "simular" | "automatico"
        public bool TravarSeAlimentaOutras { get; set; } = false;   // (0.1.22) não mexer na aux da live se ela também for para matrizes (caixas…); desligado de fábrica
        public bool AvisoSnapshot { get; set; } = true;     // (0.1.22) avisar quando a mesa estiver em outro snapshot do que a celebração costuma usar (SnapshotsMesa.cs)
        public string AuxMisturaModo { get; set; } = "desligado";
        public bool MisturaAbaixarFala { get; set; } = false;   // desligado de fábrica: o padre canta junto (só instrumentos, só sem cantor)
        public double MisturaAbaixarDb { get; set; } = -8;
        public double MisturaLimiarFala { get; set; } = -42;    // nível (dBFS, antes do fader) a partir do qual um canal de fala "está falando"
        public bool MisturaEquilibrio { get; set; } = true;
        public double MisturaVozesAcimaDb { get; set; } = 3;
        public bool MisturaLembrar { get; set; } = true;
        public Dictionary<string, string> PapelCanais { get; set; } = new Dictionary<string, string>();   // NOME DO CANAL → fala | voz | instrumento | fora   // quanto o automático pode mexer, para cima ou para baixo, do ponto de partida
        // (0.1.26, backlog 20.1) 🎧 ouvir a transmissão: onde e quanto (ligar NÃO fica guardado: nasce desligado a cada abertura)
        public string FoneSaida { get; set; } = "";          // id da saída do Windows; "" = a saída padrão
        public double FoneVolumeDb { get; set; } = -6;
        // (0.1.40, backlog 27) 🎧 ouvir a IGREJA (o som do salão) em vez da live: um microfone USB / a câmera apontada para o salão.
        // Vale para o 🎧 do computador (e do acesso remoto) e para os celulares; nunca entra na live.
        public bool OuvirIgreja { get; set; }
        public string OuvirIgrejaEntrada { get; set; } = "";   // "wasapi:…" (uma entrada do Windows)
    }

    public sealed class DispositivoSom
    {
        public string id { get; set; }
        public string nome { get; set; }
        public string grupo { get; set; }
        public int canais { get; set; }
    }

    public sealed class Som : IDisposable
    {
        public const int Taxa = 48000;
        static readonly string arquivoCfg = Path.Combine(Program.PastaDados, "som.json");
        public SomCfg Cfg { get; private set; }
        public bool Mudo { get; set; }
        public string Estado { get; private set; } = "sem som";
        public string NomeAtual { get; private set; } = "";
        public int CanaisDispositivo { get; private set; }

        readonly object trava = new object();
        readonly float[] anel = new float[Taxa * 2 * 2];   // 2 s estéreo intercalado
        int ini, qtd;                                       // em amostras (L+R = 2)
        float picoE, picoD; double somaE, somaD; int nMedidas;
        IWaveIn captura; AsioOut asio;
        NAudio.Dsp.WdlResampler conv; int taxaEntrada;
        float[] tmp = new float[0], tmpSaida = new float[0];
        public readonly Nivelador Nivel2 = new Nivelador();
        public readonly Acabamento Acab = new Acabamento();
        readonly Atraso atraso = new Atraso();

        public Som()
        {
            try { if (File.Exists(arquivoCfg)) Cfg = JsonSerializer.Deserialize<SomCfg>(File.ReadAllText(arquivoCfg)); } catch (Exception e) { Registro.Erro("ler som.json", e); }
            Cfg ??= new SomCfg();
            AplicarNivelador();
        }
        public void Salvar() { try { File.WriteAllText(arquivoCfg, JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true })); } catch (Exception e) { Registro.Erro("gravar som.json", e); } }

        public void AplicarNivelador()
        {
            Nivel2.Ligado = Cfg.Nivelar; Nivel2.AlvoLufs = Math.Clamp(Cfg.AlvoLufs, -30, -10);
            Acab.Ligado = Cfg.Acabamento; Acab.CortarGraves = Cfg.AcabGraves; Acab.EqAuto = Cfg.AcabEq; Acab.Comprimir = Cfg.AcabComp;
            Cfg.AtrasoMs = Math.Clamp(Cfg.AtrasoMs, 0, Atraso.MaxMs); atraso.Ms = Cfg.AtrasoMs;
        }

        // ---------- lista de entradas ----------
        // (0.1.40) Queda rara ao listar (29/11): para mostrar quantos canais cada driver ASIO tem, a lista abria cada driver
        // (new AsioOut) toda vez — e abrir de novo o driver que já está tocando (o ASIO é de um programa só) ou um driver
        // "doente" às vezes dá AccessViolation dentro do driver, que nenhum try segura e fecha o Cast. Agora: a contagem fica
        // guardada (asio-canais.json), o driver em uso nunca é reaberto (usa a contagem dele), cada driver novo é aberto
        // uma vez só na vida e a lista de entradas extras (só Windows) nem olha o ASIO.
        static readonly object travaAsio = new object();
        static Dictionary<string, int> canaisAsio;
        static string asioEmUso;
        static string ArqCanaisAsio => System.IO.Path.Combine(Program.PastaDados, "asio-canais.json");
        static void CarregarCanaisAsio()
        {
            if (canaisAsio != null) return;
            try { canaisAsio = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(System.IO.File.ReadAllText(ArqCanaisAsio)); } catch { }
            canaisAsio ??= new Dictionary<string, int>();
        }
        static void GuardarCanaisAsio(string nome, int canais)
        {
            lock (travaAsio)
            {
                CarregarCanaisAsio();
                if (canaisAsio.TryGetValue(nome, out var c) && c == canais) return;
                canaisAsio[nome] = canais;
                try { System.IO.File.WriteAllText(ArqCanaisAsio, System.Text.Json.JsonSerializer.Serialize(canaisAsio)); } catch { }
            }
        }

        public static List<DispositivoSom> Dispositivos(bool comAsio = true)
        {
            var l = new List<DispositivoSom>();
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    l.Add(new DispositivoSom { id = "wasapi:" + d.ID, nome = d.FriendlyName, grupo = "Entradas do Windows", canais = Canais(d) });
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    l.Add(new DispositivoSom { id = "loop:" + d.ID, nome = "Som do computador: " + d.FriendlyName, grupo = "Som do computador (o que toca na saída)", canais = Canais(d) });
            }
            catch (Exception e) { Registro.Erro("listar entradas", e); }
            if (!comAsio) return l;
            try
            {
                foreach (var n in AsioOut.GetDriverNames())
                {
                    int c = 0; bool conhecido;
                    lock (travaAsio) { CarregarCanaisAsio(); conhecido = canaisAsio.TryGetValue(n, out c) || n == asioEmUso; }
                    if (!conhecido)
                    {
                        Registro.Info("som: contando os canais do driver ASIO \"" + n + "\" (só desta vez)");
                        try { using var a = new AsioOut(n); c = a.DriverInputChannelCount; } catch { }
                        GuardarCanaisAsio(n, c);   // guarda até o 0 (driver sem a interface ligada): não tenta abrir de novo
                    }
                    l.Add(new DispositivoSom { id = "asio:" + n, nome = n + " (ASIO)", grupo = "ASIO (recomendado para mesas USB)", canais = c });
                }
            }
            catch (Exception e) { Registro.Erro("listar ASIO", e); }
            return l;
        }
        static int Canais(MMDevice d) { try { return d.AudioClient.MixFormat.Channels; } catch { return 2; } }

        // ---------- ligar a entrada escolhida ----------
        public void Aplicar()
        {
            Parar(); medirTaxa = true; abertaEm = Environment.TickCount64;
            var id = Cfg.Dispositivo ?? "";
            if (id == "") { Estado = "sem som"; NomeAtual = ""; return; }
            NomeAtual = id.StartsWith("asio:") ? id.Substring(5) : "";
            try
            {
                if (id.StartsWith("asio:")) IniciarAsio(id.Substring(5));
                else
                {
                    using var en = new MMDeviceEnumerator();
                    var dev = en.GetDevice(id.Substring(id.IndexOf(':') + 1));
                    NomeAtual = dev.FriendlyName;
                    var cap = id.StartsWith("loop:") ? new WasapiLoopbackCapture(dev) : new WasapiCapture(dev, true, 20);
                    CanaisDispositivo = cap.WaveFormat.Channels;
                    PrepararConversao(cap.WaveFormat.SampleRate);
                    medirTaxa = !id.StartsWith("loop:");
                    var fmt = cap.WaveFormat;
                    cap.DataAvailable += (s, e) => Receber(e.Buffer, e.BytesRecorded, fmt);
                    cap.RecordingStopped += (s, e) => { if (e.Exception != null) { Estado = "a entrada parou: " + e.Exception.Message; Registro.Erro("entrada de som", e.Exception); } };
                    captura = cap; cap.StartRecording();
                }
                Estado = "ok";
                Registro.Info($"som: {NomeAtual} canais {string.Join("+", Cfg.Canais)} ({CanaisDispositivo} na entrada, {taxaEntrada} Hz{(asio != null ? ", ASIO" : "")})");
            }
            catch (Exception e)
            {
                // 0x88890004 = AUDCLNT_E_DEVICE_INVALIDATED; 0x80070490 = elemento não encontrado
                var msg = e.Message.Contains("88890004") || e.Message.Contains("80070490") || e is ArgumentException
                    ? "a entrada não está conectada (a mesa está desligada ou o cabo USB saiu?) — ligue e clique em ↻"
                    : e.Message;
                Estado = "não abriu: " + msg; Registro.Erro("abrir entrada de som", e); Parar();
            }
        }

        void IniciarAsio(string nome)
        {
            lock (travaAsio) asioEmUso = nome;   // (0.1.40) a lista não reabre o driver que está em uso
            asio = new AsioOut(nome);
            NomeAtual = nome; CanaisDispositivo = asio.DriverInputChannelCount;
            GuardarCanaisAsio(nome, CanaisDispositivo);
            int c0 = Cfg.Canais.Min(), c1 = Cfg.Canais.Max();
            if (c1 > CanaisDispositivo) throw new Exception($"a entrada {c1} não existe (o driver tem {CanaisDispositivo})");
            asio.InputChannelOffset = c0 - 1;
            int n = c1 - c0 + 1;
            // 48 kHz (o da Ui24R e o da transmissão); se o driver não aceitar, tenta outras e converte
            int taxa = 0; Exception ultimo = null;
            foreach (var tx in new[] { Taxa, 44100, 96000 })
            {
                try { if (!asio.IsSampleRateSupported(tx)) continue; asio.InitRecordAndPlayback(null, n, tx); taxa = tx; break; }
                catch (Exception e) { ultimo = e; asio.Dispose(); asio = new AsioOut(nome) { InputChannelOffset = c0 - 1 }; }
            }
            if (taxa == 0)
                throw new Exception(ultimo != null && ultimo.Message.Contains("NoClock")
                    ? "o driver ASIO está sem relógio (a mesa/interface está ligada e conectada? se for o Voicemeeter, ele precisa estar aberto)"
                    : "o driver ASIO não aceitou 48 kHz nem 44,1 kHz");
            PrepararConversao(taxa);
            var buf = new float[0];
            asio.AudioAvailable += (s, e) =>
            {
                int amostras = e.SamplesPerBuffer * n;
                if (buf.Length < amostras) buf = new float[amostras];
                e.GetAsInterleavedSamples(buf);
                // aqui o "canal 1" do bloco é o c0
                Misturar(buf, e.SamplesPerBuffer, n, Cfg.Canais.Select(c => c - c0).ToArray());
            };
            asio.Play();
        }

        // (0.1.23) Missa de 29/11/2026: voz mais grave, mais lenta e com "fraturas". É o que acontece quando a entrada manda
        // 48 000 amostras por segundo mas diz (ou o driver aceitou) 44 100: o Cast "converte" 44,1→48 e cada segundo vira
        // 1,09 s (mais lento e ~1,5 semitom mais grave); o excesso enche o anel e é jogado fora de tempos em tempos (as fraturas).
        // Como o OBS faz (só estudado): converte cada fonte para a taxa da saída e acompanha o relógio de cada uma, corrigindo
        // a deriva aos pouquinhos. Aqui: (1) mede a taxa que a entrada manda DE VERDADE e corrige a conversão se ela não for a
        // que o driver diz; (2) a conversão está sempre ligada e acompanha o anel, acelerando ou freando até 0,5% (inaudível)
        // para o relógio da placa e o do computador andarem juntos — sem jogar som fora nem completar com silêncio.
        int taxaDeclarada; long quadrosMedidos; System.Diagnostics.Stopwatch relMedida; double corrDeriva;
        public int TaxaMedida { get; private set; }   // 0 = ainda medindo
        // (0.1.46) para o desempenho.csv (medição de 27/12/2026): quanto som está guardado no anel e a correção de deriva aplicada
        public double AnelMs { get { lock (trava) return qtd / 2 * 1000.0 / Taxa; } }
        public double DerivaPct => corrDeriva * 100;
        void PrepararConversao(int taxa)
        {
            taxaEntrada = taxaDeclarada = taxa; TaxaMedida = 0; quadrosMedidos = 0; relMedida = null; corrDeriva = 0;
            CriarConversor();
            lock (trava) { ini = qtd = 0; enchendo = true; }
            Nivel2.Zerar(); atraso.Zerar();
        }
        void CriarConversor()
        {
            conv = new NAudio.Dsp.WdlResampler();
            conv.SetMode(true, 0, true, 64, 32); conv.SetFilterParms(); conv.SetFeedMode(true); conv.SetRates(taxaEntrada, Taxa);
        }

        static readonly int[] taxasPadrao = { 32000, 44100, 48000, 88200, 96000 };
        bool medirTaxa = true; int suspeita, suspeita0;   // "som do computador" (loopback) só manda quando algo toca: não dá para medir
        void MedirTaxa(int quadros)
        {
            if (!medirTaxa) return;
            if (relMedida == null) { relMedida = System.Diagnostics.Stopwatch.StartNew(); quadrosMedidos = 0; return; }   // o 1º bloco só liga o relógio
            quadrosMedidos += quadros;
            double s = relMedida.Elapsed.TotalSeconds;
            if (s < 10) return;
            double medida = quadrosMedidos / s;
            int perto = taxasPadrao.OrderBy(t => Math.Abs(t - medida)).First();
            bool errada = Math.Abs(medida / taxaEntrada - 1) > 0.03 && Math.Abs(medida / perto - 1) < 0.02;
            suspeita = errada && perto == suspeita0 ? suspeita + 1 : errada ? 1 : 0; suspeita0 = errada ? perto : 0;
            if (errada && suspeita >= 2)   // duas medições seguidas (20 s) dizendo a mesma coisa
            {
                suspeita = 0;
                Registro.Info($"som: a entrada diz {taxaDeclarada} Hz mas está mandando {medida:0} Hz — o Cast passou a converter de {perto} Hz (senão o som sai lento/grave ou rápido/agudo)");
                taxaEntrada = perto; CriarConversor(); corrDeriva = 0;
                lock (trava) { ini = qtd = 0; enchendo = true; }
            }
            else if (TaxaMedida == 0 && !errada) Registro.Info($"som: a entrada manda {medida:0} Hz (o driver diz {taxaDeclarada} Hz)");
            TaxaMedida = (int)Math.Round(medida);
            relMedida.Restart(); quadrosMedidos = 0;
        }

        // WASAPI: bytes no formato do Windows -> float
        void Receber(byte[] b, int n, WaveFormat f)
        {
            int ch = f.Channels, bps = f.BitsPerSample / 8, quadros = n / (bps * ch);
            if (tmp.Length < quadros * ch) tmp = new float[quadros * ch];
            bool flutuante = f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && bps == 4);   // modo compartilhado do Windows = float 32
            for (int i = 0; i < quadros * ch; i++)
            {
                int o = i * bps;
                tmp[i] = flutuante && bps == 4 ? BitConverter.ToSingle(b, o)
                       : bps == 2 ? BitConverter.ToInt16(b, o) / 32768f
                       : bps == 3 ? ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f
                       : bps == 4 ? BitConverter.ToInt32(b, o) / 2147483648f : 0f;
            }
            Misturar(tmp, quadros, ch, Cfg.Canais.Select(c => c - 1).ToArray());
        }

        // escolhe os canais e o ganho; converte para 48 kHz; nivela, limita, mede, mudo e guarda no anel
        void Misturar(float[] src, int quadros, int ch, int[] sel)
        {
            ultDado = Environment.TickCount64;   // (0.1.37) vigia da entrada
            int a = Math.Clamp(sel[0], 0, ch - 1), b = sel.Length > 1 ? Math.Clamp(sel[1], 0, ch - 1) : a;
            float g = (float)Math.Pow(10, Cfg.GanhoDb / 20);
            var st = new float[quadros * 2];
            int noTeto = 0; float pBruto = 0; double sBruta = 0;
            for (int i = 0; i < quadros; i++)
            {
                float va = src[i * ch + a], vb = src[i * ch + b];
                float m = Math.Max(Math.Abs(va), Math.Abs(vb));
                if (m >= 0.985f) noTeto++;   // (0.1.21) chegou no máximo antes do ganho: a mesa está estourando
                if (m > pBruto) pBruto = m; sBruta += (double)m * m;
                st[i * 2] = va * g; st[i * 2 + 1] = vb * g;
            }
            lock (travaBruta) { if (pBruto > picoBruto) picoBruto = pBruto; somaBruta += sBruta; nBruta += quadros; }
            ContarEstouro(noTeto, quadros);

            MedirTaxa(quadros);
            if (conv != null)
            {
                // deriva: o anel deve ficar perto de 120 ms; mais cheio = a entrada corre na frente → "finge" que ela é um pouco
                // mais rápida (sai menos); mais vazio → o contrário. Até ±0,5%, devagar (sem mudar o tom de forma perceptível).
                if (!enchendo)
                {
                    double ms = qtd / 2 * 1000.0 / Taxa;
                    double alvo = Math.Clamp((ms - 120) / 1000.0 * 0.05, -0.005, 0.005);
                    corrDeriva += (alvo - corrDeriva) * 0.05;
                }
                conv.SetRates(taxaEntrada * (1 + corrDeriva), Taxa);
                int pedir = conv.ResamplePrepare(quadros, 2, out var inbuf, out int off);
                Array.Copy(st, 0, inbuf, off, Math.Min(pedir, quadros) * 2);
                int max = quadros * Taxa / taxaEntrada + 64;
                if (tmpSaida.Length < max * 2) tmpSaida = new float[max * 2];
                int saiu = conv.ResampleOut(tmpSaida, 0, quadros, max, 2);
                Depois(tmpSaida, saiu * 2);
            }
            else Depois(st, st.Length);
        }

        // (0.1.22) nível do som como chega da mesa (antes do Ganho e do nivelador), para o controle da aux da live
        readonly object travaBruta = new object(); float picoBruto; double somaBruta; long nBruta;
        public (double pico, double media) NivelEntrada()
        {
            lock (travaBruta)
            {
                static double Db(double v) => v <= 1e-6 ? -120 : 20 * Math.Log10(v);
                var r = (Db(picoBruto), Db(nBruta > 0 ? Math.Sqrt(somaBruta / nBruta) : 0));
                picoBruto = 0; somaBruta = 0; nBruta = 0;
                return r;
            }
        }

        // (0.1.21) Missa de 22/11/2026: a Aux da live estava com a luz vermelha acesa na mesa (+6,9 dB) e o som já chegava cortado.
        // Conta, a cada segundo de som, quantas amostras chegaram no máximo; 3 segundos assim nos últimos 30 s = aviso.
        int amostrasSeg, tetoSeg; readonly System.Collections.Generic.Queue<DateTime> segundosEstourados = new System.Collections.Generic.Queue<DateTime>();
        void ContarEstouro(int noTeto, int quadros)
        {
            int taxa = taxaEntrada > 0 ? taxaEntrada : Taxa;
            tetoSeg += noTeto; amostrasSeg += quadros;
            if (amostrasSeg < taxa) return;
            var agora = DateTime.Now;
            lock (segundosEstourados)
            {
                if (tetoSeg >= 3) segundosEstourados.Enqueue(agora);
                while (segundosEstourados.Count > 0 && (agora - segundosEstourados.Peek()).TotalSeconds > 30) segundosEstourados.Dequeue();
            }
            if (tetoSeg >= 3 && segundosEstourados.Count == 3) Registro.Info("som: a entrada está chegando estourada (no máximo) — baixe a Aux na mesa");
            amostrasSeg = tetoSeg = 0;
        }
        public bool Estourando { get { lock (segundosEstourados) { var agora = DateTime.Now; return segundosEstourados.Count(t => (agora - t).TotalSeconds <= 30) >= 3; } } }

        // já em 48 kHz: acabamento, nivelador + limitador, medidor (mostra o que vai para a transmissão), mudo
        void Depois(float[] s, int n)
        {
            Acab.Processar(s, n);
            Nivel2.Processar(s, n);
            float pe = 0, pd = 0; double se = 0, sd = 0;
            for (int i = 0; i + 1 < n; i += 2)
            {
                float l = s[i], r = s[i + 1], al = Math.Abs(l), ar = Math.Abs(r);
                if (al > pe) pe = al; if (ar > pd) pd = ar; se += l * l; sd += r * r;
            }
            lock (trava) { if (pe > picoE) picoE = pe; if (pd > picoD) picoD = pd; somaE += se; somaD += sd; nMedidas += n / 2; }
            atraso.Processar(s, n);              // o medidor mostra o som na hora; a transmissão recebe atrasado
            if (Mudo) Array.Clear(s, 0, n);      // o mudo vale na hora (depois do atraso)
            Guardar(s, n);
        }

        void Guardar(float[] s, int n)
        {
            lock (trava)
            {
                for (int i = 0; i < n; i++) { anel[(ini + qtd) % anel.Length] = s[i]; if (qtd < anel.Length) qtd++; else ini = (ini + 1) % anel.Length; }
            }
        }

        // ---------- para o codificador ----------
        public void Esvaziar() { lock (trava) { ini = qtd = 0; enchendo = true; } }

        // o som da mesa está abaixado por causa de um vídeo?
        public bool Abaixado => Cfg.AbaixarComVideo && VideoComSom();
        static bool VideoComSom() { foreach (var v in FonteVideo.Ativas.Keys) if (v.TocandoComSom) return true; return false; }
        float abaixo = 1f; float[] somVideo = new float[0];

        // entrega exatamente "quadros" (completa com silêncio se faltar; joga fora o excesso se acumular)
        // + som dos vídeos tocando, com o som da mesa abaixado enquanto isso
        public void Ler(float[] dst, int quadros)
        {
            lock (travaLer) { ultLerTx = Environment.TickCount64; LerMistura(dst, quadros); }
            Avisar(dst, quadros * 2);            // (0.1.26, backlog 20) 🎧 o mesmo som que vai para a live
        }

        // ---------- (0.1.26, backlog 20) 🎧 ouvir a transmissão: no computador (Fone) e nos celulares ----------
        // Cada bloco de 10 ms que sai vai para quem está ouvindo. Fora do ar ninguém lê o som: aí a "bomba" lê a mesma
        // mistura no mesmo ritmo, enquanto houver alguém ouvindo (e para sozinha quando a live/gravação começa a ler).
        public event Action<float[], int> Saiu;
        public event Action<float[], int> SaiuSemMesa;   // (0.1.37) vídeos + entradas extras, sem a mesa (saída NDI)
        // (0.1.40, backlog 32b) mix-minus: tudo MENOS o "som do computador" (loop:). É a volta para a reunião pelo NDI Webcam:
        // o som da reunião entra no Cast pelo som do computador; se voltasse para ela, os convidados ouviriam a própria voz (eco).
        public event Action<float[], int> SaiuSemComputador;
        float[] semComp = new float[0];
        float[] soSemMesa = new float[0];
        readonly object travaLer = new object(); long ultLerTx; bool foneLendo;
        int ouvintes; Thread bomba;
        void Avisar(float[] s, int n)
        {
            var h = Saiu; if (h != null) try { h(s, n); } catch (Exception e) { Registro.Erro("ouvir a transmissão", e); }
            if (igreja == null) { var r = Retorno; if (r != null) try { r(s, n); } catch (Exception e) { Registro.Erro("🎧 retorno", e); } }
        }

        // ---------- (0.1.40, backlog 27) 🎧 o retorno: a live (padrão) ou a igreja (uma entrada apontada para o salão) ----------
        // Missa de 06/12/2026: de casa só se ouvia a mistura da live, não o que sai nas caixas. O 🎧 e os celulares ouvem o
        // "Retorno": a mistura da live ou, com "Ouvir a igreja", só essa entrada (aberta enquanto alguém ouve; não vai para a live).
        public event Action<float[], int> Retorno;
        volatile EntradaExtra igreja; int ouvRetorno;
        public string EstadoIgreja => igreja == null ? "" : igreja.Nome + " · " + igreja.Estado;
        public void OuvinteRetorno(bool entra)
        {
            lock (travaLer) ouvRetorno = Math.Max(0, ouvRetorno + (entra ? 1 : -1));
            Ouvinte(entra);
            AjustarIgreja();
        }
        public void AjustarIgreja()
        {
            EntradaExtra fechar = null, abrir = null;
            lock (travaLer)
            {
                bool quer = ouvRetorno > 0 && Cfg.OuvirIgreja && (Cfg.OuvirIgrejaEntrada ?? "").StartsWith("wasapi:");
                if (igreja != null && (!quer || igreja.Id != Cfg.OuvirIgrejaEntrada)) { fechar = igreja; igreja = null; }
                if (quer && igreja == null) abrir = new EntradaExtra(Cfg.OuvirIgrejaEntrada);
                if (abrir != null) igreja = abrir;
            }
            if (fechar != null) { fechar.Dispose(); Registro.Info("🎧 ouvir a igreja: fechado (" + fechar.Nome + ")"); }
            if (abrir != null)
            {
                Registro.Info("🎧 ouvir a igreja: " + abrir.Nome + " (" + abrir.Estado + ")");
                var fio = new Thread(() => BombearIgreja(abrir)) { IsBackground = true, Name = "ouvir igreja", Priority = ThreadPriority.AboveNormal };
                fio.Start();
            }
        }
        void BombearIgreja(EntradaExtra e)
        {
            const int bloco = Taxa / 100;
            var amostras = new float[bloco * 2];
            var rel = System.Diagnostics.Stopwatch.StartNew(); long n = 0;
            while (igreja == e)
            {
                double alvo = n * 10.0, agora = rel.Elapsed.TotalMilliseconds;
                if (agora < alvo) { Thread.Sleep(Math.Max(1, (int)(alvo - agora))); continue; }
                if (agora - alvo > 200) n = (long)(agora / 10.0);
                try { e.Ler(amostras, bloco); var r = Retorno; r?.Invoke(amostras, amostras.Length); } catch (Exception ex) { Registro.Erro("ouvir a igreja", ex); }
                n++;
            }
        }
        public void Ouvinte(bool entra)
        {
            lock (travaLer)
            {
                ouvintes = Math.Max(0, ouvintes + (entra ? 1 : -1));
                if (ouvintes > 0 && bomba == null) { bomba = new Thread(Bombear) { IsBackground = true, Name = "ouvir", Priority = ThreadPriority.AboveNormal }; bomba.Start(); }
            }
        }
        void Bombear()
        {
            const int bloco = Taxa / 100;
            var amostras = new float[bloco * 2];
            var rel = System.Diagnostics.Stopwatch.StartNew(); long n = 0;
            bool lendoAntes = false;
            while (true)
            {
                lock (travaLer) if (ouvintes == 0) { bomba = null; return; }
                double alvo = n * 10.0, agora = rel.Elapsed.TotalMilliseconds;
                if (agora < alvo) { Thread.Sleep(Math.Max(1, (int)(alvo - agora))); continue; }
                if (agora - alvo > 200) n = (long)(agora / 10.0);        // o computador engasgou: não tenta "alcançar"
                bool leu = false;
                lock (travaLer)
                    if (Environment.TickCount64 - ultLerTx >= 300)      // a live/gravação não está lendo
                    {
                        // (0.1.40, backlog 28) começando a ler fora do ar: o anel ficou parado e cheio (até 2 s de som velho
                        // que ninguém ia ouvir). Antes a proteção contra atraso jogava fora e registrava "a entrada adiantou,
                        // descartei ~1940 ms" a cada liga/desliga do 🎧 — parecia um buraco na live, mas era só som velho.
                        // Agora esvazia em silêncio e o fone começa do "agora". No ar isto nunca roda (a live lê a cada 10 ms).
                        if (!lendoAntes) { lock (trava) { ini = qtd = 0; enchendo = true; } }
                        foneLendo = true;
                        try { LerMistura(amostras, bloco); leu = true; } catch (Exception e) { Registro.Erro("ouvir (fora do ar)", e); }
                        finally { foneLendo = false; }
                    }
                if (leu) Avisar(amostras, amostras.Length);
                lendoAntes = leu;
                n++;
            }
        }
        void LerMistura(float[] dst, int quadros)
        {
            LerMesa(dst, quadros);
            int n = quadros * 2;
            bool video = VideoComSom();
            float alvo = video && Cfg.AbaixarComVideo ? (float)Math.Pow(10, Math.Clamp(Cfg.AbaixarDb, -90, 0) / 20) : 1f;
            // (0.1.7) volume da mesa pedido pela cena do ar, andando junto com a transição
            bool mexeMesa = !rMesa.Parada || rMesa.Atual != 1f;
            if (alvo != 1f || abaixo != 1f || mexeMesa)
            {
                // abaixar com vídeo: desce em ~0,3 s, volta em ~0,8 s (sem degrau)
                float k = alvo < abaixo ? 1f / (Taxa * 0.3f / 4) : 1f / (Taxa * 0.8f / 4);
                for (int i = 0; i < n; i += 2)
                {
                    abaixo += (alvo - abaixo) * k; if (Math.Abs(abaixo - alvo) < 1e-4f) abaixo = alvo;
                    float g = abaixo * rMesa.Proximo();
                    dst[i] *= g; dst[i + 1] *= g;
                }
            }
            bool somou = false;
            // (0.1.37) só os vídeos e as entradas extras, sem a mesa: vai pela saída NDI para o OBS (a mesa chega lá direto)
            var hSo = SaiuSemMesa; if (hSo != null) { if (soSemMesa.Length < n) soSemMesa = new float[n]; Array.Clear(soSemMesa, 0, n); }
            var hMm = SaiuSemComputador; if (hMm != null && semComp.Length < n) semComp = new float[n];
            if (video)
            {
                if (somVideo.Length < n) somVideo = new float[n];
                Array.Clear(somVideo, 0, n);
                float g = (float)Math.Pow(10, Math.Clamp(Cfg.VolumeVideoDb, -30, 12) / 20);
                foreach (var v in FonteVideo.Ativas.Keys) v.SomarSom(somVideo, quadros, g);
                if (!Mudo)
                {
                    for (int i = 0; i < n; i += 2)
                    {
                        float gv = rVideo.Proximo(); dst[i] += somVideo[i] * gv; dst[i + 1] += somVideo[i + 1] * gv;
                        if (hSo != null) { soSemMesa[i] += somVideo[i] * gv; soSemMesa[i + 1] += somVideo[i + 1] * gv; }
                    }
                    somou = true;
                }
            }
            // entradas extras da cena (som do computador, microfone USB…)
            EntradaExtra[] lista; lock (travaExtras) lista = extras.Values.ToArray();
            foreach (var e in lista)
            {
                Rampa r; lock (travaExtras) if (!rExtras.TryGetValue(e.Id, out r)) continue;
                if (somExtra.Length < n) somExtra = new float[n];
                e.Ler(somExtra, quadros);
                if (Mudo || (r.Parada && r.Atual == 0f)) { for (int i = 0; i < n; i += 2) r.Proximo(); continue; }
                for (int i = 0; i < n; i += 2)
                {
                    float g = r.Proximo(); dst[i] += somExtra[i] * g; dst[i + 1] += somExtra[i + 1] * g;
                    if (hSo != null) { soSemMesa[i] += somExtra[i] * g; soSemMesa[i + 1] += somExtra[i + 1] * g; }
                    if (hMm != null && e.Id.StartsWith("loop:")) { semComp[i] -= somExtra[i] * g; semComp[i + 1] -= somExtra[i + 1] * g; }
                }
                somou = true;
            }
            if (hSo != null) { try { hSo(soSemMesa, n); } catch (Exception e) { Registro.Erro("som para a saída NDI", e); } }
            if (hMm != null)
            {
                // semComp guardou (com sinal trocado) o som do computador: tudo − ele, com o mesmo teto suave
                for (int i = 0; i < n; i++) { float s = dst[i] + semComp[i], a = Math.Abs(s); semComp[i] = a > 0.85f ? Math.Sign(s) * (0.85f + 0.1f * MathF.Tanh((a - 0.85f) / 0.1f)) : s; }
                try { hMm(semComp, n); } catch (Exception e) { Registro.Erro("som sem o computador (NDI)", e); }
                Array.Clear(semComp, 0, n);
            }
            if (somou)
                // soma; acima de −1 dB entra um teto suave (o vídeo já vem masterizado, a mesa já passou pelo limitador)
                for (int i = 0; i < n; i++)
                {
                    float s = dst[i], a = Math.Abs(s);
                    if (a > 0.85f) dst[i] = Math.Sign(s) * (0.85f + 0.1f * MathF.Tanh((a - 0.85f) / 0.1f));
                }
        }

        // ---------- (0.1.7) som de cada cena ----------
        readonly object travaExtras = new object();
        readonly Dictionary<string, EntradaExtra> extras = new Dictionary<string, EntradaExtra>();
        readonly Dictionary<string, Rampa> rExtras = new Dictionary<string, Rampa>();
        readonly Rampa rMesa = new Rampa(), rVideo = new Rampa();
        float[] somExtra = new float[0];
        public string SomDaCena { get; private set; } = "padrão (mesa + vídeos)";
        public bool CenaMuda { get; private set; }

        static float Lin(double db) => (float)Math.Pow(10, Math.Clamp(db, -60, 12) / 20);

        // a cena do ar mudou (ou a configuração dela): leva cada volume ao alvo em "ms"
        public void DefinirCena(List<SomFonte> fontes, int ms)
        {
            int amostras = Math.Max(1, ms * Taxa / 1000);
            float mesa = 1, video = 1; var alvos = new Dictionary<string, float>();
            if (fontes != null)
            {
                mesa = 0; video = 0;
                foreach (var f in fontes.Where(f => f.Ligada))
                {
                    var g = Lin(f.VolumeDb);
                    if (f.Tipo == "mesa") mesa = Math.Max(mesa, g);
                    else if (f.Tipo == "video") video = Math.Max(video, g);
                    else if (f.Tipo == "entrada" && !string.IsNullOrEmpty(f.Dispositivo)) alvos[f.Dispositivo] = Math.Max(alvos.TryGetValue(f.Dispositivo, out var x) ? x : 0, g);
                }
            }
            lock (travaExtras)
            {
                rMesa.Ir(mesa, amostras); rVideo.Ir(video, amostras);
                foreach (var id in alvos.Keys) if (!rExtras.ContainsKey(id)) rExtras[id] = new Rampa { Atual = 0, Alvo = 0 };
                foreach (var kv in rExtras) kv.Value.Ir(alvos.TryGetValue(kv.Key, out var g) ? g : 0, amostras);
            }
            CenaMuda = mesa == 0 && video == 0 && alvos.Values.All(v => v == 0);
            SomDaCena = fontes == null ? "padrão (mesa + vídeos)"
                : CenaMuda ? "esta cena está SEM SOM (transmissão muda)"
                : string.Join(" + ", fontes.Where(f => f.Ligada).Select(f => f.Tipo == "mesa" ? "mesa" : f.Tipo == "video" ? "vídeos" : (string.IsNullOrEmpty(f.Nome) ? "outra entrada" : f.Nome)));
        }

        // abre as entradas que alguma cena usa e fecha as que ninguém usa mais
        public void AtualizarExtras(IEnumerable<string> ids)
        {
            var quero = new HashSet<string>(ids.Where(i => !string.IsNullOrEmpty(i) && (i.StartsWith("wasapi:") || i.StartsWith("loop:"))));
            List<EntradaExtra> fechar = new List<EntradaExtra>(); List<string> abrir;
            lock (travaExtras)
            {
                foreach (var id in extras.Keys.Where(k => !quero.Contains(k)).ToList()) { fechar.Add(extras[id]); extras.Remove(id); }
                abrir = quero.Where(q => !extras.ContainsKey(q)).ToList();
            }
            foreach (var e in fechar) e.Dispose();
            foreach (var id in abrir)
            {
                var e = new EntradaExtra(id);
                lock (travaExtras) { extras[id] = e; if (!rExtras.ContainsKey(id)) rExtras[id] = new Rampa { Atual = 0, Alvo = 0 }; }
            }
        }
        public object EstadoExtras() { lock (travaExtras) return extras.Values.Select(e => new { id = e.Id, nome = e.Nome, estado = e.Estado }).ToList(); }

        // (0.1.13) colchão de 60 ms: a entrada chega em pacotes de 10–20 ms (WASAPI/ASIO) e o codificador lê de 10 em 10 ms.
        // Antes o anel começava vazio e cada leitura que pegava o anel "no meio" do pacote completava com silêncio —
        // um buraco de poucos ms várias vezes por segundo = estalos na transmissão (medido na live de 15/11: ~15/s;
        // o medidor não mostrava porque mede antes do anel). Agora só lê depois de juntar 60 ms; se esvaziar, junta de novo.
        bool enchendo = true;
        const int Colchao = Taxa * 2 * 60 / 1000;                  // 60 ms estéreo
        void LerMesa(float[] dst, int quadros)
        {
            int n = quadros * 2;
            lock (trava)
            {
                // (0.1.35, item 36) mais de 400 ms guardados (antes 250): o relógio da placa correu na frente e a correção suave
                // (±0,5%) não deu conta. Volta para 120 ms (o alvo da correção; antes 60, que logo faltava) e emenda com 5 ms de
                // transição (o fim do trecho jogado fora vai sumindo enquanto o novo entra), para não estalar.
                int max = Taxa * 2 * 400 / 1000;
                if (qtd > max)
                {
                    int alvo = Taxa * 2 * 120 / 1000;
                    int jogar = qtd - alvo; jogar -= jogar % 2;
                    int fade = Math.Min(Taxa * 2 * 5 / 1000, alvo); fade -= fade % 2;
                    int novo = (ini + jogar) % anel.Length;
                    for (int i = 0; i < fade; i++)
                    {
                        float k = (i / 2 + 1f) / (fade / 2 + 1f);
                        int pn = (novo + i) % anel.Length, pv = (ini + i) % anel.Length;
                        anel[pn] = anel[pv] * (1f - k) + anel[pn] * k;
                    }
                    ini = novo; qtd -= jogar; descartes++;
                    Registro.Info("som: a entrada adiantou, descartei " + jogar / 96 + " ms com transição (descarte nº " + descartes + ")");
                }
                if (enchendo && qtd < Colchao + n) { Array.Clear(dst, 0, n); return; }
                enchendo = false;
                int tem = Math.Min(n, qtd); tem -= tem % 2;
                for (int i = 0; i < tem; i++) dst[i] = anel[(ini + i) % anel.Length];
                ini = (ini + tem) % anel.Length; qtd -= tem;
                if (tem < n)
                {
                    // faltou som: termina o bloco descendo suave até zero (sem degrau) e junta o colchão de novo
                    float ue = tem >= 2 ? dst[tem - 2] : 0, ud = tem >= 2 ? dst[tem - 1] : 0; int resto = (n - tem) / 2;
                    for (int i = 0; i < resto; i++) { float k = 1f - (i + 1f) / resto; dst[tem + i * 2] = ue * k; dst[tem + i * 2 + 1] = ud * k; }
                    enchendo = true;
                    if (foneLendo) return;          // (0.1.26) fora do ar (só o 🎧 lendo): não conta nem registra
                    faltas++;
                    // (0.1.17) registro com a hora; se virar rajada (o problema antigo), só as 20 primeiras e depois 1 resumo por minuto
                    var agora = DateTime.Now;
                    if (faltas <= 20) Registro.Info("som: faltou som da entrada (falta nº " + faltas + ")");
                    else if ((agora - ultimoResumo).TotalSeconds >= 60) { Registro.Info("som: " + faltas + " faltas desde que o Cast abriu"); ultimoResumo = agora; }
                }
            }
        }
        int faltas, descartes; DateTime ultimoResumo;
        public int Faltas => faltas;         // quantas vezes o som da entrada faltou (cada uma = um estalinho suave)
        public int Descartes => descartes;   // quantas vezes a entrada adiantou demais e o Cast jogou fora o excesso

        // nível desde a última leitura (dBFS): pico e média
        public (double pe, double pd, double re, double rd) Nivel()
        {
            lock (trava)
            {
                static double Db(double v) => v <= 1e-6 ? -120 : 20 * Math.Log10(v);
                var r = (Db(picoE), Db(picoD), Db(nMedidas > 0 ? Math.Sqrt(somaE / nMedidas) : 0), Db(nMedidas > 0 ? Math.Sqrt(somaD / nMedidas) : 0));
                picoE = picoD = 0; somaE = somaD = 0; nMedidas = 0;
                return r;
            }
        }

        // ---------- (0.1.37) vigia da entrada ----------
        // Missa de 20/12/2026: o som da live sumiu de vez e não voltou nem mexendo nos ajustes. Uma entrada USB/ASIO manda
        // som o tempo todo (até o silêncio); se ficar 3 s sem mandar nada, ela travou: o Cast fecha e abre de novo sozinho.
        long ultDado, abertaEm; DateTime proxReabrir;
        public int Reaberturas { get; private set; }
        public long MsSemSom => Environment.TickCount64 - Math.Max(ultDado, abertaEm);
        // chamado a cada segundo (linha da tela); devolve um aviso quando reabriu
        public string Vigiar()
        {
            var id = Cfg.Dispositivo ?? "";
            if (id == "" || id.StartsWith("loop:")) return null;            // o som do computador só manda quando algo toca
            bool parou = Estado.StartsWith("a entrada parou");
            bool mudo = (captura != null || asio != null) && MsSemSom > 3000;
            bool fechada = captura == null && asio == null && Estado.StartsWith("não abriu");
            if (!parou && !mudo && !fechada) return null;
            if (DateTime.Now < proxReabrir) return null;
            proxReabrir = DateTime.Now.AddSeconds(fechada ? 30 : 10);
            var motivo = parou ? Estado : fechada ? Estado : $"a entrada ficou {MsSemSom / 1000} s sem mandar som";
            Registro.Info($"som: {motivo} — reabrindo a entrada sozinho");
            Aplicar();
            Reaberturas++;
            return Estado == "ok" ? $"🔊 O som da mesa tinha parado de chegar ({motivo}) e o Cast reabriu a entrada sozinho." : null;
        }

        void Parar()
        {
            try { captura?.StopRecording(); } catch { }
            try { (captura as IDisposable)?.Dispose(); } catch { }
            captura = null;
            try { asio?.Stop(); asio?.Dispose(); } catch { }
            asio = null; CanaisDispositivo = 0;
            lock (travaAsio) asioEmUso = null;
        }

        public void Dispose()
        {
            Parar();
            lock (travaExtras) { foreach (var e in extras.Values) e.Dispose(); extras.Clear(); }
        }
    }
}
