// A mesa de corte: cenas, preview e programa, transições. Roda numa linha própria a 30 quadros por segundo.
// A tela (HTML) só manda comandos (Comando) e recebe o estado; os monitores vão por um buffer compartilhado.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace MiguelAngelusCast.Motor
{
    public sealed class CenaCfg
    {
        public string Id { get; set; }
        public string Nome { get; set; }
        public string Fonte { get; set; }          // ver Fonte.Criar
        public bool Preencher { get; set; }        // false = caber (mostra a imagem inteira)
        // (0.1.2) camadas: a fonte principal pode ocupar só um retângulo (Ret) e outras fontes vão por cima dela
        public float[] Ret { get; set; }           // x, y, largura, altura em fração do quadro; null = tela toda
        public List<Camada> Camadas { get; set; } = new List<Camada>();
        public bool SemSobrepor { get; set; }      // não leva as imagens de "em todas as cenas"
        // (0.1.7) som desta cena; null = padrão (a mesa + o som dos vídeos); lista vazia ou tudo desligado = transmissão muda
        public List<SomFonte> Som { get; set; }
        // (0.1.10) câmera PTZ da cena: a posição salva aqui (coordenadas, não um preset da câmera) e o rastreio a partir dela
        public string Camera { get; set; } = "";     // id da câmera PTZ desta cena (vazio = nenhuma)
        public PtzCena Ptz { get; set; }
        public string Rastreio { get; set; } = "";   // "" = fica parada | "achar" = centraliza e para | "seguir" = segue
        public string Pessoa { get; set; } = "";     // id do cadastro guardado (vazio = o maior rosto / o rosto em uso)
        // (0.1.14) movimento programado: quando a cena entra no ar, a câmera anda devagar da posição salva (Ptz) até PtzFim
        public PtzCena PtzFim { get; set; }
        public int MovVel { get; set; } = 2;         // 1 muito lenta | 2 lenta | 3 média | 4 rápida
        public bool MovVaiVolta { get; set; }        // vai e volta até a cena sair do ar
        // (0.1.37) perfil da cena: "" = aparece em todos os computadores; "Casa" ou "Igreja" = só naquele perfil
        public string Perfil { get; set; } = "";
    }

    // (0.1.37) Perfis: cada computador usa as cenas do seu perfil (as cenas vão pela nuvem; o perfil escolhido não vai).
    // Pedido do usuário em 20/12/2026: as cenas da igreja não são usadas em casa, e vice-versa; e as de fora nem abrem
    // as câmeras (não pesam no processador).
    public static class PerfilLocal
    {
        public static readonly string[] Nomes = { "Casa", "Igreja" };
        static readonly string arquivo = Path.Combine(Program.PastaDados, "perfil.json");   // só deste computador (fora da nuvem)
        static string atual;
        public static string Atual
        {
            get
            {
                if (atual != null) return atual;
                try { if (File.Exists(arquivo)) atual = JsonSerializer.Deserialize<string>(File.ReadAllText(arquivo)); } catch { }
                if (!Nomes.Contains(atual))
                {
                    // primeira vez: o computador da igreja (DESKTOP-OPM863B) começa no perfil Igreja; os outros, em Casa
                    atual = string.Equals(Environment.MachineName, "DESKTOP-OPM863B", StringComparison.OrdinalIgnoreCase) ? "Igreja" : "Casa";
                    Gravar(); Registro.Info("perfil deste computador: " + atual + " (escolhido pelo nome do computador; dá para trocar nos Ajustes)");
                }
                return atual;
            }
        }
        public static void Escolher(string p) { if (!Nomes.Contains(p)) return; atual = p; Gravar(); Registro.Info("perfil deste computador: " + p); }
        static void Gravar() { try { File.WriteAllText(arquivo, JsonSerializer.Serialize(atual)); } catch (Exception e) { Registro.Erro("gravar perfil.json", e); } }
        public static bool Mostra(CenaCfg c) => string.IsNullOrEmpty(c.Perfil) || c.Perfil == Atual;
    }

    // (0.1.33) uma cena pedida pela aba 🎓 Treinamento: Tipo "janela" (Fonte = janela:…), "eu" (só a câmera) ou "celular"
    public sealed class CenaTreino
    {
        public string Chave { get; set; }
        public string Nome { get; set; }
        public string Fonte { get; set; }
        public string Tipo { get; set; } = "janela";
    }

    // Uma fonte de som da cena: "mesa" (a entrada dos Ajustes › Som), "video" (o som dos vídeos) ou "entrada"
    // (outra entrada do Windows: microfone USB, outra placa ou o som do computador "loop:…")
    public sealed class SomFonte
    {
        public string Tipo { get; set; } = "mesa";
        public string Dispositivo { get; set; } = "";
        public string Nome { get; set; } = "";
        public double VolumeDb { get; set; } = 0;
        public bool Ligada { get; set; } = true;
        public SomFonte Copia() => (SomFonte)MemberwiseClone();
    }

    // Uma camada por cima da fonte principal (câmera no canto, logo, selo AO VIVO, letras do MiguelAngelus…)
    public sealed class Camada
    {
        public string Id { get; set; }
        public string Nome { get; set; }
        public string Fonte { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float L { get; set; } = 1;
        public float A { get; set; } = 1;
        public bool Preencher { get; set; }
        public bool Moldura { get; set; }
        public int Opacidade { get; set; } = 100;
        public bool Ligada { get; set; } = true;
        public bool Atras { get; set; }            // (0.1.4) atrás da fonte principal (fundo)
        public bool Celular { get; set; }          // (0.1.33) moldura de celular em volta (tela do celular nos treinamentos)
    }

    public sealed class MesaCfg
    {
        public List<CenaCfg> Cenas { get; set; } = new List<CenaCfg>();
        public List<Camada> Sobrepor { get; set; } = new List<Camada>();   // (0.1.2) imagens em todas as cenas (menos as da capa)
        public string Preview { get; set; }
        public string Programa { get; set; }
        public string Efeito { get; set; } = "esmaecer";   // corte | esmaecer | pagina
        public int DuracaoMs { get; set; } = 500;
        // (0.1.44) tamanho em que a mesa monta as cenas: vem do perfil deste computador (QualidadePerfil.AlturaMesa) ao abrir
        // o Cast; não vai para o mesa.json (que a nuvem leva para o outro computador)
        [System.Text.Json.Serialization.JsonIgnore] public int Largura { get; set; } = 1920;
        [System.Text.Json.Serialization.JsonIgnore] public int Altura { get; set; } = 1080;
        public int Qps { get; set; } = 30;
        public bool Miniaturas { get; set; } = true;       // (0.1.9) miniatura ao vivo em cada botão de cena (Ajustes › Aparência)
        public string WebcamResolucao { get; set; } = "1280x720";   // (0.1.35) tamanho pedido à câmera USB (1280x720 | 1920x1080)
        public bool PerfisSeparados { get; set; }   // (0.1.37) as cenas antigas já foram separadas em Casa/Igreja
        // (0.1.40) qualidade de cada perfil (Casa / Igreja): vai pela nuvem com o mesa.json, então dá para ajustar a da igreja de casa
        public Dictionary<string, QualidadePerfil> Qualidade { get; set; } = new Dictionary<string, QualidadePerfil>();
    }

    // (0.1.40) pedido de 22/12/2026: resolução e qualidade por perfil. Aplicada ao abrir o Cast e ao trocar o perfil;
    // o que se escolhe nos Ajustes vai para o perfil deste computador. A qualidade automática (baixar no meio da live) não mexe aqui.
    public sealed class QualidadePerfil
    {
        public int Kbps { get; set; }                 // taxa do vídeo
        public int AlturaSaida { get; set; }          // 1080 | 720
        public string Codificador { get; set; }       // "auto" | h264_nvenc | …
        public string WebcamResolucao { get; set; }   // 1280x720 | 1920x1080 (o que se pede à câmera USB)
        // (0.1.44) em que tamanho a mesa monta as cenas: 1080 (padrão) ou 720 (≈ metade do trabalho do processador em cada quadro,
        // e a saída NDI para o OBS também fica menor). Vale ao abrir o Cast.
        public int AlturaMesa { get; set; }
        // (0.1.45) onde a mesa monta as cenas: "placa" (padrão, Direct3D 11, como o OBS) ou "processador" (o jeito de antes).
        // Vale ao abrir o Cast; se a placa não abrir, monta no processador sozinho.
        public string Montagem { get; set; }
        public QualidadePerfil Copia() => (QualidadePerfil)MemberwiseClone();
    }

    public sealed class Mesa : IDisposable
    {
        public const int ML = 640, MA = 360;                     // tamanho dos monitores na tela
        static readonly string arquivoCfg = Path.Combine(Program.PastaDados, "mesa.json");

        public MesaCfg Cfg { get; private set; }
        readonly ConcurrentQueue<Action> comandos = new ConcurrentQueue<Action>();
        readonly Dictionary<string, Fonte> fontes = new Dictionary<string, Fonte>();
        sealed class Desenhada { public Imagem img; public long seq = -1; public Fonte fonte; public bool preencher, composta; public int chave; }
        readonly Dictionary<string, Desenhada> desenhadas = new Dictionary<string, Desenhada>();
        int verCamadas;                                           // muda a cada edição de camadas (redesenha)
        Imagem saida, preto;
        readonly Thread laco; volatile bool rodando = true;

        // transição em andamento
        string de, para; Stopwatch relTrans; string efeitoTrans; int durTrans;

        // monitores (preview em cima, programa embaixo, RGBA), escritos aqui e lidos pela tela
        public IntPtr Monitores; public int MonitoresTamanho => ML * MA * 4 * 2 + MiniL * MiniA * 4 * MiniMax;
        // (0.1.9) miniaturas das cenas, depois dos dois monitores: uma por cena, na ordem dos botões
        public const int MiniL = 192, MiniA = 108, MiniMax = 40;
        int proxMini;
        public void DefinirMiniaturas(bool on) => Fazer(() => { Cfg.Miniaturas = on; Salvar(); Avisar(); });
        public volatile bool TelaOculta;                    // (0.1.35) a janela do Cast está minimizada
        public volatile bool Aliviar;                       // (0.1.37) processador no limite: sem prévia nem miniaturas, monitor do programa a 7 q/s
        public event Action<long> MonitoresProntos;          // nº do quadro
        public event Action<string> EstadoMudou;             // JSON do estado
        public event Action<Imagem> QuadroDeSaida;           // para gravação/transmissão (etapa 2)
        public event Action<CenaCfg> ProgramaTrocou;         // (0.1.40) a cena começou a entrar no ar (modo OBS)

        // números para a tela
        public double QpsReal, MsQuadro; public long Atrasos;

        public Mesa()
        {
            Cfg = Carregar();
            ArrumarPreviewPrograma();   // (0.1.37) preview e programa do perfil deste computador
            AplicarWebcamDoPerfil();    // (0.1.40) tamanho da câmera USB do perfil (sem perfil guardado: o de sempre)
            AplicarTamanhoDoPerfil();   // (0.1.44) 1080p ou 720p
            laco = new Thread(Rodar) { IsBackground = true, Name = "mesa", Priority = ThreadPriority.AboveNormal };
        }

        public void Iniciar(IntPtr monitores) { Monitores = monitores; laco.Start(); }

        static MesaCfg Carregar()
        {
            try
            {
                if (File.Exists(arquivoCfg))
                {
                    var c = JsonSerializer.Deserialize<MesaCfg>(File.ReadAllText(arquivoCfg)) ?? Padrao();
                    c.Sobrepor ??= new List<Camada>();
                    foreach (var k in c.Cenas.Where(x => x.Camadas != null).SelectMany(x => x.Camadas).Concat(c.Sobrepor)) k.Fonte = AcharImagem(k.Fonte);
                    foreach (var x in c.Cenas) { x.Camadas = Limpar(x.Camadas); x.Ret = Limpar(x.Ret); }
                    c.Sobrepor = Limpar(c.Sobrepor);
                    foreach (var x in c.Cenas) x.Perfil ??= "";
                    c.Qualidade ??= new Dictionary<string, QualidadePerfil>();
                    if (!c.PerfisSeparados) SepararPerfis(c);
                    return c;
                }
            }
            catch (Exception e) { Registro.Erro("ler mesa.json", e); }
            return Padrao();
        }
        // (0.1.37) primeira vez com perfis: cena com câmera USB (a PIXY de casa) → Casa; cena com câmera de rede (NDI que não
        // é o telão/letras do MiguelAngelus) → Igreja; o resto (capa, letras, imagens, treinamento, podcast) fica em todos.
        // Depois o usuário ajusta pelo botão direito na cena.
        static void SepararPerfis(MesaCfg c)
        {
            int casa = 0, igreja = 0;
            foreach (var x in c.Cenas)
            {
                if (!string.IsNullOrEmpty(x.Perfil)) continue;   // treinamento e podcast também: as cenas deles usam a câmera USB de casa
                var specs = new[] { x.Fonte }.Concat((x.Camadas ?? new List<Camada>()).Select(k => k.Fonte)).Where(s => s != null)
                    .Select(s => (s.StartsWith("recorte:") || s.StartsWith("pedaco:")) && s.Contains('|') ? s.Substring(s.IndexOf('|') + 1) : s).ToList();
                bool usb = specs.Any(s => s.StartsWith("webcam:"));
                bool rede = specs.Any(s => s.StartsWith("ndi:") && !s.Contains("(MiguelAngelus "));
                if (usb && !rede) { x.Perfil = "Casa"; casa++; }
                else if (rede && !usb) { x.Perfil = "Igreja"; igreja++; }
            }
            c.PerfisSeparados = true;
            Registro.Info($"perfis: cenas separadas pela primeira vez ({casa} em Casa, {igreja} na Igreja, {c.Cenas.Count - casa - igreja} em todos)");
            try { File.WriteAllText(arquivoCfg, JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true })); } catch (Exception e) { Registro.Erro("gravar mesa.json", e); }
        }

        // (0.1.37) as cenas deste computador (perfil atual), na ordem dos botões
        public List<CenaCfg> CenasVisiveis() => Cfg.Cenas.ToList().Where(PerfilLocal.Mostra).ToList();
        public void DefinirPerfilCena(string id, string perfil) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            c.Perfil = PerfilLocal.Nomes.Contains(perfil) ? perfil : "";
            Registro.Info($"cena {c.Nome}: perfil {(c.Perfil == "" ? "todos" : c.Perfil)}");
            ArrumarPreviewPrograma(); LimparFontes(); Salvar(); Avisar();
        });
        public void TrocarPerfil(string perfil) => Fazer(() =>
        {
            PerfilLocal.Escolher(perfil);
            AplicarWebcamDoPerfil();   // (0.1.40) antes de LimparFontes: a câmera USB reabre já no tamanho do perfil
            ArrumarPreviewPrograma(); LimparFontes(); Salvar(); Avisar();
        });

        // ---------- (0.1.40) qualidade por perfil ----------
        readonly object travaQual = new object();
        public QualidadePerfil QualidadeDo(string perfil)
        {
            lock (travaQual) return Cfg.Qualidade.TryGetValue(perfil ?? "", out var q) && q != null ? q.Copia() : null;
        }
        // taxa, resolução e codificador do perfil (a câmera USB do perfil fica como estava)
        public void GuardarQualidade(string perfil, int kbps, int altura, string codificador)
        {
            if (!PerfilLocal.Nomes.Contains(perfil)) return;
            lock (travaQual)
            {
                if (!Cfg.Qualidade.TryGetValue(perfil, out var q) || q == null) Cfg.Qualidade[perfil] = q = new QualidadePerfil { WebcamResolucao = Cfg.WebcamResolucao };
                q.Kbps = kbps; q.AlturaSaida = altura; q.Codificador = codificador;
            }
            Fazer(Salvar);
        }
        public void DefinirWebcamResolucao(string res) => Fazer(() =>
        {
            res = res == "1920x1080" ? "1920x1080" : "1280x720";
            lock (travaQual)
            {
                Cfg.WebcamResolucao = res;
                if (Cfg.Qualidade.TryGetValue(PerfilLocal.Atual, out var q) && q != null) q.WebcamResolucao = res;
                else Cfg.Qualidade[PerfilLocal.Atual] = new QualidadePerfil { WebcamResolucao = res };
            }
            if (FonteWebcam.Resolucao != res) { FonteWebcam.Resolucao = res; Registro.Info("câmera USB: " + res.Replace('x', '×') + " (perfil " + PerfilLocal.Atual + ")"); LimparFontes(); }
            Salvar(); Avisar();
        });
        // (0.1.44) tamanho da mesa do perfil: só ao abrir (a linha da mesa ainda não começou)
        public int AlturaMesaDoPerfil(string perfil)
        {
            lock (travaQual) return Cfg.Qualidade.TryGetValue(perfil ?? "", out var q) && q?.AlturaMesa == 720 ? 720 : 1080;
        }
        void AplicarTamanhoDoPerfil()
        {
            if (AlturaMesaDoPerfil(PerfilLocal.Atual) == 720) { Cfg.Largura = 1280; Cfg.Altura = 720; }
            else { Cfg.Largura = 1920; Cfg.Altura = 1080; }
            Registro.Info($"mesa: cenas montadas em {Cfg.Largura}×{Cfg.Altura} (perfil {PerfilLocal.Atual})");
        }
        // (0.1.45) montar na placa de vídeo ou no processador (por perfil, vale ao abrir)
        public string MontagemDoPerfil(string perfil)
        {
            lock (travaQual) return Cfg.Qualidade.TryGetValue(perfil ?? "", out var q) && q?.Montagem == "processador" ? "processador" : "placa";
        }
        public void DefinirMontagem(string perfil, string montagem)
        {
            if (!PerfilLocal.Nomes.Contains(perfil)) return;
            lock (travaQual)
            {
                if (!Cfg.Qualidade.TryGetValue(perfil, out var q) || q == null) Cfg.Qualidade[perfil] = q = new QualidadePerfil { WebcamResolucao = Cfg.WebcamResolucao };
                q.Montagem = montagem == "processador" ? "processador" : "placa";
            }
            Fazer(Salvar);
        }
        // o que está valendo agora: "placa: NVIDIA GeForce …" ou "processador"
        public volatile string MontagemAgora = "processador";
        Placa placa;
        static readonly bool medir = Environment.GetEnvironmentVariable("CAST_MEDIR") == "1";   // só em cópias de teste
        int segMedidos;
        // (teste) guarda um quadro em PNG na pasta registro, para comparar placa × processador
        void FotoDeTeste(Imagem img, string nome)
        {
            try
            {
                using var b = new System.Drawing.Bitmap(img.L, img.A, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var r = b.LockBits(new System.Drawing.Rectangle(0, 0, img.L, img.A), System.Drawing.Imaging.ImageLockMode.WriteOnly, b.PixelFormat);
                for (int y = 0; y < img.A; y++) System.Runtime.InteropServices.Marshal.Copy(img.Px, y * img.L * 4, r.Scan0 + y * r.Stride, img.L * 4);
                b.UnlockBits(r);
                b.Save(Path.Combine(Program.PastaDados, "registro", $"quadro-{nome}-{(placa != null ? "placa" : "processador")}.png"));
            }
            catch (Exception e) { Registro.Erro("foto de teste", e); }
        }
        // roda o desenho na placa; se der erro, larga a placa (daí em diante tudo no processador) e devolve false
        bool NaPlaca(Action a)
        {
            if (placa == null) return false;
            try { a(); return true; }
            catch (Exception e)
            {
                Registro.Erro("placa de vídeo: erro ao montar a cena — daqui em diante a mesa monta no processador", e);
                try { placa.Dispose(); } catch { }
                placa = null; MontagemAgora = "processador (a placa deu erro)";
                return false;
            }
        }

        public void DefinirAlturaMesa(string perfil, int altura)
        {
            if (!PerfilLocal.Nomes.Contains(perfil)) return;
            lock (travaQual)
            {
                if (!Cfg.Qualidade.TryGetValue(perfil, out var q) || q == null) Cfg.Qualidade[perfil] = q = new QualidadePerfil { WebcamResolucao = Cfg.WebcamResolucao };
                q.AlturaMesa = altura == 720 ? 720 : 1080;
            }
            Fazer(Salvar);
        }
        void AplicarWebcamDoPerfil()
        {
            string r;
            lock (travaQual) r = Cfg.Qualidade.TryGetValue(PerfilLocal.Atual, out var q) && !string.IsNullOrEmpty(q?.WebcamResolucao) ? q.WebcamResolucao : Cfg.WebcamResolucao;
            FonteWebcam.Resolucao = r == "1920x1080" ? "1920x1080" : "1280x720";
        }
        // a cena do preview (e a do ar, se nada estiver em transição) tem de ser deste perfil
        void ArrumarPreviewPrograma()
        {
            var vis = CenasVisiveis(); if (vis.Count == 0) return;
            if (Cena(Cfg.Preview) is CenaCfg p && !PerfilLocal.Mostra(p)) Cfg.Preview = vis[0].Id;
            if (relTrans == null && Cena(Cfg.Programa) is CenaCfg g && !PerfilLocal.Mostra(g)) Cfg.Programa = vis.FirstOrDefault(x => x.Fonte?.StartsWith("capa:") == true)?.Id ?? vis[0].Id;
        }

        // backup vindo de outro computador: as imagens das camadas ficam na pasta "capa" daqui
        static string AcharImagem(string spec)
        {
            if (spec == null || !spec.StartsWith("imagem:")) return spec;
            var p = spec.Substring(7);
            if (File.Exists(p)) return spec;
            var aqui = Path.Combine(Capa.Pasta, Path.GetFileName(p));
            return File.Exists(aqui) ? "imagem:" + aqui : spec;
        }
        static MesaCfg Padrao()
        {
            var c = new MesaCfg();
            c.Cenas.Add(new CenaCfg { Id = "barras", Nome = "Barras de teste", Fonte = "barras" });
            c.Cenas.Add(new CenaCfg { Id = "preto", Nome = "Tela preta", Fonte = "cor:#000000" });
            c.Cenas.Add(new CenaCfg { Id = "vinho", Nome = "Fundo vinho", Fonte = "cor:#5a1520" });
            c.Preview = "barras"; c.Programa = "preto";
            return c;
        }
        void Salvar()
        {
            try { string json; lock (travaQual) json = JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true }); File.WriteAllText(arquivoCfg, json); }
            catch (Exception e) { Registro.Erro("gravar mesa.json", e); }
        }

        // ---------- comandos (chamados pela tela; executados na linha da mesa) ----------
        public void Fazer(Action a) => comandos.Enqueue(a);

        public void PorNoPreview(string id) => Fazer(() => { if (Cena(id) != null) { Cfg.Preview = id; Salvar(); Avisar(); } });
        public void Transicao() => Fazer(() => { PedidosTroca++; Comecar(Cfg.Preview, true); });
        // (0.1.5) Stream Deck: corte seco, sem mudar o efeito escolhido; e acesso às cenas por número ou nome
        public void Corte() => Fazer(() => { PedidosTroca++; Comecar(Cfg.Preview, true, "corte"); });
        // (0.1.9) quantas vezes Transição/Corte foram apertados (o roteiro sabe que a troca foi pedida mesmo se o
        // Preview já é a cena do ar — ex.: uma câmera só, mudando de posição)
        public volatile int PedidosTroca;
        public CenaCfg AcharCena(string q)
        {
            var cs = CenasVisiveis(); if (string.IsNullOrWhiteSpace(q)) return null;
            if (int.TryParse(q, out var n)) return n >= 1 && n <= cs.Count ? cs[n - 1] : null;
            return cs.FirstOrDefault(c => c.Id == q) ?? cs.FirstOrDefault(c => string.Equals(c.Nome?.Trim(), q.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? cs.FirstOrDefault(c => c.Fonte == q);
        }
        public void Direto(string id) => Fazer(() => Comecar(id, false));
        public void Efeito(string ef, int ms) => Fazer(() => { Cfg.Efeito = ef; Cfg.DuracaoMs = Math.Clamp(ms, 100, 5000); Salvar(); Avisar(); });
        public void NovaCena(string nome, string fonte, bool preencher) => NovaCena(nome, fonte, preencher, "c" + DateTime.Now.Ticks.ToString("x"));
        public void NovaCena(string nome, string fonte, bool preencher, string id) => Fazer(() =>
        {
            if (Cena(id) != null) return;
            Cfg.Cenas.Add(new CenaCfg { Id = id, Nome = string.IsNullOrWhiteSpace(nome) ? "Cena" : nome.Trim(), Fonte = fonte, Preencher = preencher, Perfil = (fonte ?? "").StartsWith("capa:") ? "" : PerfilLocal.Atual });   // (0.1.37) cena nova fica no perfil deste computador
            Salvar(); Avisar();
        });
        public void ApagarCena(string id) => Fazer(() =>
        {
            if (id == Cfg.Programa || id == para) return;                // a que está no ar não sai
            Cfg.Cenas.RemoveAll(c => c.Id == id);
            if (Cfg.Preview == id) Cfg.Preview = CenasVisiveis().FirstOrDefault()?.Id ?? Cfg.Cenas.FirstOrDefault()?.Id;
            if (desenhadas.Remove(id, out var dd)) placa?.EsquecerConsumidor(dd);
            foreach (var k in pequenas.Keys.Where(k => k.StartsWith(id + "@")).ToList()) { placa?.EsquecerConsumidor(pequenas[k]); pequenas.Remove(k); }
            LimparFontes(); Salvar(); Avisar();
        });
        public void Mover(string id, int delta) => Fazer(() =>
        {
            int i = Cfg.Cenas.FindIndex(c => c.Id == id), j = i + Math.Sign(delta);
            while (j >= 0 && j < Cfg.Cenas.Count && !PerfilLocal.Mostra(Cfg.Cenas[j])) j += Math.Sign(delta);   // (0.1.37) pula as cenas de outro perfil
            if (i < 0 || delta == 0 || j < 0 || j >= Cfg.Cenas.Count) return;
            (Cfg.Cenas[i], Cfg.Cenas[j]) = (Cfg.Cenas[j], Cfg.Cenas[i]);
            Salvar(); Avisar();
        });
        // (0.1.3) arrastar a cena com o mouse: tira de onde está e põe na posição "pos" (0 = primeira)
        public void MoverPara(string id, int pos) => Fazer(() =>
        {
            int i = Cfg.Cenas.FindIndex(c => c.Id == id);
            if (i < 0) return;
            var c = Cfg.Cenas[i]; Cfg.Cenas.RemoveAt(i);
            // (0.1.37) "pos" conta só as cenas deste perfil: põe antes da que está nessa posição na tela
            var vis = Cfg.Cenas.Where(PerfilLocal.Mostra).ToList();
            int real = pos <= 0 ? (vis.Count > 0 ? Cfg.Cenas.IndexOf(vis[0]) : 0)
                     : pos >= vis.Count ? (vis.Count > 0 ? Cfg.Cenas.IndexOf(vis[^1]) + 1 : Cfg.Cenas.Count)
                     : Cfg.Cenas.IndexOf(vis[pos]);
            Cfg.Cenas.Insert(Math.Clamp(real, 0, Cfg.Cenas.Count), c);
            Salvar(); Avisar();
        });
        // (0.1.7) botão direito na cena: duplicar (leva tudo: fonte, camadas, fundo, posições) e renomear
        public void Duplicar(string id) => Fazer(() =>
        {
            int i = Cfg.Cenas.FindIndex(c => c.Id == id); if (i < 0) return;
            var o = Cfg.Cenas[i];
            var nomes = Cfg.Cenas.Select(c => c.Nome).ToHashSet();
            string nome = o.Nome + " (cópia)"; for (int n = 2; nomes.Contains(nome); n++) nome = $"{o.Nome} (cópia {n})";
            var copia = new CenaCfg
            {
                Id = "c" + DateTime.Now.Ticks.ToString("x"), Nome = nome, Fonte = o.Fonte, Preencher = o.Preencher,
                Ret = o.Ret?.ToArray(), SemSobrepor = o.SemSobrepor, Som = o.Som?.Select(s => s.Copia()).ToList(),
                Camera = o.Camera, Ptz = o.Ptz?.Copia(), Rastreio = o.Rastreio, Pessoa = o.Pessoa,
                PtzFim = o.PtzFim?.Copia(), MovVel = o.MovVel, MovVaiVolta = o.MovVaiVolta, Perfil = o.Perfil,
                Camadas = o.Camadas.Select(k => new Camada
                {
                    Id = "k" + Guid.NewGuid().ToString("N").Substring(0, 8), Nome = k.Nome, Fonte = k.Fonte, X = k.X, Y = k.Y, L = k.L, A = k.A,
                    Preencher = k.Preencher, Moldura = k.Moldura, Opacidade = k.Opacidade, Ligada = k.Ligada, Atras = k.Atras, Celular = k.Celular
                }).ToList()
            };
            Cfg.Cenas.Insert(i + 1, copia);
            Registro.Info($"cena duplicada: {o.Nome} → {nome}");
            Salvar(); Avisar();
        });
        // (0.1.7) som da cena. SomMudou(fontes, ms) avisa o Som quando a cena do ar muda (ms = a duração da transição)
        public event Action<List<SomFonte>, int> SomMudou;
        public void DefinirSom(string id, List<SomFonte> fontes) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            c.Som = fontes?.Where(s => s != null && (s.Tipo == "mesa" || s.Tipo == "video" || (s.Tipo == "entrada" && !string.IsNullOrWhiteSpace(s.Dispositivo))))
                .Take(8).Select(s => { s.VolumeDb = Math.Clamp(s.VolumeDb, -60, 12); return s; }).ToList();
            Salvar(); Avisar();
            if (id == Cfg.Programa && relTrans == null) SomMudou?.Invoke(c.Som, 150);
            EntradasDeSomMudaram?.Invoke();
        });
        public event Action EntradasDeSomMudaram;
        public List<string> EntradasDeSom() => Cfg.Cenas.ToList().Where(c => c.Som != null).SelectMany(c => c.Som)
            .Where(s => s.Tipo == "entrada" && !string.IsNullOrEmpty(s.Dispositivo)).Select(s => s.Dispositivo).Distinct().ToList();
        public void AvisarSom() => Fazer(() => SomMudou?.Invoke(Cena(Cfg.Programa)?.Som, 0));
        public void Renomear(string id, string nome) => Fazer(() =>
        {
            var c = Cena(id); if (c == null || string.IsNullOrWhiteSpace(nome)) return;
            c.Nome = nome.Trim().Length > 60 ? nome.Trim().Substring(0, 60) : nome.Trim();
            Salvar(); Avisar();
        });
        public void PedirEstado() => Fazer(Avisar);

        // (0.1.10) câmera da cena: escolher a câmera, o rastreio e a pessoa; e gravar/esquecer a posição
        public void DefinirCamera(string id, string camera, string rastreio, string pessoa) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            camera ??= "";
            if (c.Ptz != null && c.Ptz.Camera != camera) c.Ptz = null;          // trocou de câmera: a posição era da outra
            if (c.PtzFim != null && c.PtzFim.Camera != camera) c.PtzFim = null;
            c.Rastreio = rastreio is "achar" or "seguir" ? rastreio : "";
            c.Pessoa = pessoa ?? "";
            c.Camera = camera;
            Salvar(); Avisar();
        });
        public void GravarPtz(string id, PtzCena p, bool fim = false) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            if (fim) c.PtzFim = p?.Copia(); else c.Ptz = p?.Copia();
            if (p != null) { c.Camera = p.Camera; if (c.Ptz != null && c.Ptz.Camera != p.Camera) c.Ptz = null; if (c.PtzFim != null && c.PtzFim.Camera != p.Camera) c.PtzFim = null; }
            var qual = fim ? "ponto final do movimento" : "posição";
            Registro.Info(p != null ? $"{qual} salvo(a) na cena {c.Nome}: {p.Texto()}" : $"{qual} esquecido(a) na cena {c.Nome}");
            Salvar(); Avisar();
        });
        // (0.1.14) velocidade e modo do movimento programado
        public void DefinirMovimento(string id, int vel, bool vaiVolta) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            c.MovVel = Math.Clamp(vel, 1, 4); c.MovVaiVolta = vaiVolta;
            Salvar(); Avisar();
        });
        // a configuração de uma cena para quem está fora da linha da mesa (roteiro, botões): só leitura
        public CenaCfg CenaPara(string id) => string.IsNullOrEmpty(id) ? null : Cfg.Cenas.ToList().FirstOrDefault(x => x.Id == id);

        // (0.1.2) camadas de uma cena; gravar = false enquanto arrasta (só redesenha)
        public void DefinirCamadas(string id, string nome, float[] ret, List<Camada> camadas, bool semSobrepor, bool gravar) => Fazer(() =>
        {
            var c = Cena(id); if (c == null) return;
            if (!string.IsNullOrWhiteSpace(nome)) c.Nome = nome.Trim();
            c.Ret = Limpar(ret); c.Camadas = Limpar(camadas); c.SemSobrepor = semSobrepor;
            verCamadas++;
            if (gravar) { LimparFontes(); Salvar(); }
            Avisar();
        });
        public void DefinirSobrepor(List<Camada> camadas, bool gravar) => Fazer(() =>
        {
            Cfg.Sobrepor = Limpar(camadas); verCamadas++;
            if (gravar) { LimparFontes(); Salvar(); }
            Avisar();
        });
        // ---------- (0.1.33) 🎓 Treinamento online ----------
        // As cenas do treinamento têm id "trn-…", ficam no grupo 🎓 Treinamento e não levam as camadas "em todas as cenas"
        // da igreja (SemSobrepor). Cada cena de janela leva duas camadas próprias: 👤 eu (a câmera, num canto) e
        // 📱 celular (com a moldura); os botões da aba ligam e desligam as duas em todas as cenas do treinamento de uma vez.
        public const string TrnEu = "trn-eu", TrnCel = "trn-cel", TrnLogo = "trn-logo", TrnSelo = "trn-selo";
        static readonly float[] RetComCelular = { 0, 0, .755f, 1 };
             // com o celular à direita, a janela encolhe para a esquerda
        public void TreinoMontar(List<CenaTreino> lista, string eu, string cel, string logo = null, string selo = null) => Fazer(() =>
        {
            var velhas = Cfg.Cenas.Where(c => c.Id.StartsWith("trn-")).ToList();
            Camada Modelo(string id) => velhas.SelectMany(c => c.Camadas).FirstOrDefault(k => k.Id == id);
            var mEu = Modelo(TrnEu); var mCel = velhas.Where(c => c.Fonte?.StartsWith("janela:") == true).SelectMany(c => c.Camadas).FirstOrDefault(k => k.Id == TrnCel);
            bool euOn = mEu?.Ligada ?? true, celOn = mCel?.Ligada ?? false, logoOn = Modelo(TrnLogo)?.Ligada ?? false, seloOn = Modelo(TrnSelo)?.Ligada ?? true;
            // 🏛 logo da paróquia e 🏷 selo do Cast, pequenos, lado a lado no canto de cima à direita (acima do celular)
            void Marcas(CenaCfg c, bool janelaComCel)
            {
                if (!string.IsNullOrWhiteSpace(logo)) c.Camadas.Add(new Camada { Id = TrnLogo, Nome = "🏛 Logo", Fonte = "imagem:" + logo, X = .765f, Y = .018f, L = .075f, A = .08f, Opacidade = 100, Ligada = logoOn });
                if (!string.IsNullOrWhiteSpace(selo)) c.Camadas.Add(new Camada { Id = TrnSelo, Nome = "🏷 Selo do Cast", Fonte = "imagem:" + selo, X = .843f, Y = .03f, L = .147f, A = .055f, Opacidade = 100, Ligada = seloOn });
            }
            var fundoAntes = mEu?.Fonte != null && mEu.Fonte.StartsWith("recorte:") && mEu.Fonte.Contains('|') ? mEu.Fonte.Substring(8, mEu.Fonte.IndexOf('|') - 8) : null;
            Camada CamEu(bool ligada) => new Camada { Id = TrnEu, Nome = "👤 Eu", Fonte = fundoAntes != null ? "recorte:" + fundoAntes + "|" + eu : eu, X = mEu?.X ?? .015f, Y = mEu?.Y ?? .725f, L = mEu?.L ?? .19f, A = mEu?.A ?? .255f, Preencher = true, Moldura = true, Opacidade = 100, Ligada = ligada };
            Camada CamCel(float x, float y, float l, float a, bool ligada) => new Camada { Id = TrnCel, Nome = "📱 Celular", Fonte = cel, X = x, Y = y, L = l, A = a, Preencher = true, Opacidade = 100, Ligada = ligada, Celular = true };
            var manter = new HashSet<string>();
            foreach (var t in lista ?? new List<CenaTreino>())
            {
                if (string.IsNullOrWhiteSpace(t?.Chave)) continue;
                var id = "trn-" + t.Chave.Trim(); manter.Add(id);
                var c = Cena(id); if (c == null) { c = new CenaCfg { Id = id, Perfil = PerfilLocal.Atual }; Cfg.Cenas.Add(c); }   // (0.1.37) no perfil de quem montou
                c.Nome = "🎓 " + (string.IsNullOrWhiteSpace(t.Nome) ? t.Chave : t.Nome.Trim());
                c.SemSobrepor = true; c.Ret = null; c.Camadas = new List<Camada>();
                if (t.Tipo == "eu") { c.Fonte = string.IsNullOrWhiteSpace(eu) ? "barras" : fundoAntes != null ? "recorte:" + fundoAntes + "|" + eu : eu; c.Preencher = true; Marcas(c, false); }
                else if (t.Tipo == "celular")
                {
                    c.Fonte = "cor:#1b1b20"; c.Preencher = false;
                    if (!string.IsNullOrWhiteSpace(cel)) c.Camadas.Add(CamCel(.3f, .03f, .4f, .94f, true));
                    if (!string.IsNullOrWhiteSpace(eu)) c.Camadas.Add(CamEu(euOn));
                    Marcas(c, false);
                }
                else
                {
                    c.Fonte = t.Fonte; c.Preencher = false;
                    if (!string.IsNullOrWhiteSpace(cel))
                    {
                        c.Camadas.Add(CamCel(mCel?.X ?? .765f, mCel?.Y ?? .125f, mCel?.L ?? .225f, mCel?.A ?? .865f, celOn));
                        if (celOn) c.Ret = RetComCelular.ToArray();
                    }
                    if (!string.IsNullOrWhiteSpace(eu)) c.Camadas.Add(CamEu(euOn));
                    Marcas(c, celOn && !string.IsNullOrWhiteSpace(cel));
                }
            }
            // as que saíram da lista vão embora (menos a que está no ar)
            Cfg.Cenas.RemoveAll(c => c.Id.StartsWith("trn-") && !manter.Contains(c.Id) && c.Id != Cfg.Programa && c.Id != para);
            Registro.Info($"treinamento: {manter.Count} cenas montadas");
            verCamadas++; LimparFontes(); Salvar(); Avisar();
        });
        // ---------- (0.1.36) 🎙 Podcast: as cenas "pod-…" (abertura, todos, cada pessoa, já voltamos, encerramento, vinhetas) ----------
        public const string PodNome = "pod-nome", PodAssunto = "pod-assunto", PodLogo = "pod-logo";
        static float AlturaDe(float l, int pl, int pa) => l * 1920f * pa / pl / 1080f;
        public void PodcastMontar(PodcastCfg cfg, string logo) => Fazer(() =>
        {
            cfg ??= new PodcastCfg();
            FontePodcast.Logo = logo;
            var pessoas = (cfg.Pessoas ?? new List<PodPessoa>()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Camera)).Take(Podcast.MaxPessoas)
                .Select(p => new PodPessoa { Nome = p.Nome, Funcao = p.Funcao, Camera = FontePedaco.Montar(p.Pedaco, p.Camera) }).ToList();   // (0.1.40) o quadrinho do convidado de longe
            var fundo = "cor:" + (string.IsNullOrWhiteSpace(cfg.Cor) ? "#14213d" : cfg.Cor.Trim());
            // (0.1.36) o que foi ajustado no Ao vivo (lugar e tamanho das camadas, camadas acrescentadas) volta depois de montar de novo
            var antes = Cfg.Cenas.Where(c => c.Id.StartsWith("pod-")).ToDictionary(c => c.Id, c => (cam: (c.Camadas ?? new List<Camada>()).ToList(), ret: c.Ret?.ToArray(), fonte: c.Fonte));
            int nAntes = Cfg.Cenas.Count(c => System.Text.RegularExpressions.Regex.IsMatch(c.Id, @"^pod-p\d$"));
            void Restaurar(CenaCfg c)
            {
                if (!antes.TryGetValue(c.Id, out var v)) return;
                if (c.Id == "pod-todos" && nAntes != pessoas.Count) return;   // mudou o número de pessoas: a grade é outra
                foreach (var k in c.Camadas)
                {
                    var o = v.cam.FirstOrDefault(x => x.Id == k.Id); if (o == null || ((k.Id ?? "").StartsWith("pod-cam") && o.Fonte != k.Fonte)) continue;
                    k.X = o.X; k.Y = o.Y; k.L = o.L; k.A = o.A; k.Moldura = o.Moldura; k.Opacidade = o.Opacidade; k.Atras = o.Atras;
                    if ((k.Id ?? "").StartsWith("pod-cam")) k.Preencher = o.Preencher;
                }
                foreach (var o in v.cam.Where(x => !(x.Id ?? "").StartsWith("pod-")))
                    if (c.Camadas.Count < 12) c.Camadas.Add(o);
                if (v.ret != null && v.fonte == c.Fonte) c.Ret = v.ret;   // o recorte só vale para a mesma câmera
            }
            var manter = new HashSet<string>();
            CenaCfg Pegar(string id, string nome)
            {
                manter.Add(id);
                var c = Cena(id); if (c == null) { c = new CenaCfg { Id = id, Perfil = PerfilLocal.Atual }; Cfg.Cenas.Add(c); }   // (0.1.37) no perfil de quem montou
                c.Nome = "🎙 " + nome; c.SemSobrepor = true; c.Ret = null; c.Camadas = new List<Camada>();
                return c;
            }
            Camada CamNome(int n, float x, float y, float l) => new Camada { Id = PodNome + n, Nome = "🏷 Nome " + n, Fonte = "podcast:nome:" + n, X = x, Y = y, L = l, A = AlturaDe(l, Podcast.NomeL, Podcast.NomeA), Preencher = true, Opacidade = 100, Ligada = cfg.Nomes };
            Camada CamAssunto(float x, float y, float l) => new Camada { Id = PodAssunto, Nome = "💬 Assunto", Fonte = "podcast:assunto", X = x, Y = y, L = l, A = AlturaDe(l, Podcast.AssL, Podcast.AssA), Preencher = true, Opacidade = 100, Ligada = cfg.Assunto };
            void Marca(CenaCfg c, float x, float y)
            {
                if (!string.IsNullOrWhiteSpace(logo)) c.Camadas.Add(new Camada { Id = PodLogo, Nome = "🏛 Logo", Fonte = "imagem:" + logo, X = x, Y = y, L = .075f, A = .08f, Opacidade = 100, Ligada = cfg.Logo });
            }
            // vinheta de abertura (vídeo com música), abertura
            if (!string.IsNullOrWhiteSpace(cfg.VideoAbertura)) { var v = Pegar("pod-vinheta", "Vinheta de abertura"); v.Fonte = "video:" + cfg.VideoAbertura.Trim(); v.Preencher = false; }
            var ab = Pegar("pod-abertura", "Abertura"); ab.Fonte = "podcast:abertura"; ab.Preencher = true;
            // todos juntos: lado a lado (2), três colunas (3) ou grade 2×2 (4), sobre a cor do programa; faixa de cima para o assunto
            if (pessoas.Count > 0)
            {
                var t = Pegar("pod-todos", pessoas.Count == 1 ? "Conversa" : "Todos juntos");
                if (pessoas.Count == 1)
                {
                    t.Fonte = pessoas[0].Camera; t.Preencher = true;
                    t.Camadas.Add(CamNome(1, .035f, .79f, .36f));
                    t.Camadas.Add(CamAssunto(.035f, .035f, .5f)); Marca(t, .905f, .03f);
                }
                else
                {
                    t.Fonte = fundo; t.Preencher = true;
                    const float topo = .12f, base_ = .975f, mx = .015f, gap = .012f;
                    var quadros = new List<float[]>();
                    if (pessoas.Count == 4)
                    {
                        float l = (1 - 2 * mx - gap) / 2, a = (base_ - topo - gap) / 2;
                        for (int i = 0; i < 4; i++) quadros.Add(new[] { mx + (i % 2) * (l + gap), topo + (i / 2) * (a + gap), l, a });
                    }
                    else
                    {
                        int n = pessoas.Count; float l = (1 - 2 * mx - (n - 1) * gap) / n;
                        for (int i = 0; i < n; i++) quadros.Add(new[] { mx + i * (l + gap), topo, l, base_ - topo });
                    }
                    for (int i = 0; i < pessoas.Count; i++)
                    {
                        var q = quadros[i];
                        t.Camadas.Add(new Camada { Id = "pod-cam" + (i + 1), Nome = "🎥 " + (string.IsNullOrWhiteSpace(pessoas[i].Nome) ? "Pessoa " + (i + 1) : pessoas[i].Nome.Trim()), Fonte = pessoas[i].Camera, X = q[0], Y = q[1], L = q[2], A = q[3], Preencher = true, Opacidade = 100, Ligada = true });
                    }
                    for (int i = 0; i < pessoas.Count; i++)
                    {
                        var q = quadros[i]; float l = Math.Min(q[2] * .94f, .34f), a = AlturaDe(l, Podcast.NomeL, Podcast.NomeA);
                        t.Camadas.Add(CamNome(i + 1, q[0] + q[2] * .03f, q[1] + q[3] - a - .02f, l));
                    }
                    t.Camadas.Add(CamAssunto(.2f, .018f, .6f)); Marca(t, .015f, .018f);
                }
                // cada pessoa em tela cheia
                for (int i = 0; i < pessoas.Count; i++)
                {
                    var p = pessoas[i];
                    var c = Pegar("pod-p" + (i + 1), string.IsNullOrWhiteSpace(p.Nome) ? "Pessoa " + (i + 1) : p.Nome.Trim());
                    c.Fonte = p.Camera; c.Preencher = true;
                    c.Camadas.Add(CamNome(i + 1, .035f, .79f, .36f));
                    c.Camadas.Add(CamAssunto(.035f, .035f, .5f)); Marca(c, .905f, .03f);
                }
            }
            var vj = Pegar("pod-volta", "Já voltamos"); vj.Fonte = "podcast:volta"; vj.Preencher = true;
            var fim = Pegar("pod-fim", "Encerramento"); fim.Fonte = "podcast:fim"; fim.Preencher = true;
            if (!string.IsNullOrWhiteSpace(cfg.VideoEncerramento)) { var v = Pegar("pod-vinheta-fim", "Vinheta de encerramento"); v.Fonte = "video:" + cfg.VideoEncerramento.Trim(); v.Preencher = false; }
            foreach (var c in Cfg.Cenas.Where(c => manter.Contains(c.Id))) { Restaurar(c); c.Camadas = Limpar(c.Camadas); c.Ret = Limpar(c.Ret); }
            // (0.1.40, backlog 32b) o som da reunião (os convidados de longe) entra nas cenas da conversa, junto com a mesa e os vídeos
            bool somMudou = false;
            foreach (var c in Cfg.Cenas.Where(c => manter.Contains(c.Id) && (c.Id == "pod-todos" || System.Text.RegularExpressions.Regex.IsMatch(c.Id, @"^pod-p\d$"))))
            {
                var antesSom = c.Som == null ? "" : string.Join(";", c.Som.Select(s => s.Tipo + s.Dispositivo));
                c.Som = string.IsNullOrWhiteSpace(cfg.SomReuniao) ? null : new List<SomFonte> { new SomFonte { Tipo = "mesa" }, new SomFonte { Tipo = "video" }, new SomFonte { Tipo = "entrada", Dispositivo = cfg.SomReuniao.Trim(), Nome = "Reunião (convidados)" } };
                somMudou |= antesSom != (c.Som == null ? "" : string.Join(";", c.Som.Select(s => s.Tipo + s.Dispositivo)));
            }
            if (somMudou) EntradasDeSomMudaram?.Invoke();
            // as que saíram (uma pessoa a menos, vinheta tirada) vão embora, menos a que está no ar
            Cfg.Cenas.RemoveAll(c => c.Id.StartsWith("pod-") && !manter.Contains(c.Id) && c.Id != Cfg.Programa && c.Id != para);
            Registro.Info($"podcast: {manter.Count} cenas montadas ({pessoas.Count} pessoas)");
            verCamadas++; LimparFontes(); Salvar(); Avisar();
        });
        /// <summary>🏷 nomes, 💬 assunto e 🏛 logo, ligados e desligados de uma vez em todas as cenas do podcast.</summary>
        public void PodcastLigar(string qual, bool ligada) => Fazer(() =>
        {
            Func<string, bool> eh = qual switch { "nomes" => id => id.StartsWith(PodNome), "assunto" => id => id == PodAssunto, "logo" => id => id == PodLogo, _ => _ => false };
            foreach (var k in Cfg.Cenas.Where(c => c.Id.StartsWith("pod-")).SelectMany(c => c.Camadas ?? new List<Camada>()).Where(k => eh(k.Id ?? ""))) k.Ligada = ligada;
            verCamadas++; Salvar(); Avisar();
        });
        public void TreinoLigar(string qual, bool ligada, string fundo = null) => Fazer(() =>
        {
            string id = qual switch { "cel" => TrnCel, "logo" => TrnLogo, "selo" => TrnSelo, _ => TrnEu };
            if (qual == "fundo")
            {
                // 🌄 a camada 👤 passa a ser a câmera recortada, com o fundo escolhido (e volta a ser a câmera pura)
                foreach (var k in Cfg.Cenas.Where(c => c.Id.StartsWith("trn-")).SelectMany(c => c.Camadas).Where(k => k.Id == TrnEu))
                {
                    var cam = k.Fonte.StartsWith("recorte:") && k.Fonte.Contains('|') ? k.Fonte.Substring(k.Fonte.IndexOf('|') + 1) : k.Fonte;
                    k.Fonte = ligada ? "recorte:" + (string.IsNullOrWhiteSpace(fundo) ? "desfoque" : fundo) + "|" + cam : cam;
                }
                // a cena "Só eu" (a câmera é a própria cena) também
                foreach (var c in Cfg.Cenas.Where(c => c.Id == "trn-so-eu" && !string.IsNullOrEmpty(c.Fonte) && c.Fonte != "barras"))
                {
                    var cam = c.Fonte.StartsWith("recorte:") && c.Fonte.Contains('|') ? c.Fonte.Substring(c.Fonte.IndexOf('|') + 1) : c.Fonte;
                    c.Fonte = ligada ? "recorte:" + (string.IsNullOrWhiteSpace(fundo) ? "desfoque" : fundo) + "|" + cam : cam;
                }
                verCamadas++; LimparFontes(); Salvar(); Avisar();
                return;
            }
            foreach (var c in Cfg.Cenas.Where(c => c.Id.StartsWith("trn-")))
            {
                var k = c.Camadas.FirstOrDefault(x => x.Id == id); if (k == null) continue;
                if (id == TrnCel && c.Fonte?.StartsWith("janela:") != true) continue;   // na cena "só o celular" ele fica sempre
                k.Ligada = ligada;
                if (id == TrnCel)
                {
                    c.Ret = ligada ? RetComCelular.ToArray() : null;
                }
            }
            verCamadas++; Salvar(); Avisar();
        });

        static float[] Limpar(float[] r)
        {
            if (r == null || r.Length != 4) return null;
            float l = Math.Clamp(r[2], .02f, 2), a = Math.Clamp(r[3], .02f, 2);
            float x = Math.Clamp(r[0], Math.Min(0, 1 - l), Math.Max(0, 1 - l)), y = Math.Clamp(r[1], Math.Min(0, 1 - a), Math.Max(0, 1 - a));
            if (Math.Abs(x) < .001f && Math.Abs(y) < .001f && Math.Abs(l - 1) < .001f && Math.Abs(a - 1) < .001f) return null;   // tela toda
            return new[] { x, y, l, a };
        }
        static List<Camada> Limpar(List<Camada> l) => (l ?? new List<Camada>()).Where(k => k != null && !string.IsNullOrWhiteSpace(k.Fonte)
            && !k.Fonte.StartsWith("video:") && !k.Fonte.StartsWith("capa:")).Take(12).Select(k =>
        {
            k.Id = string.IsNullOrWhiteSpace(k.Id) ? "k" + Guid.NewGuid().ToString("N").Substring(0, 8) : k.Id;
            k.L = Math.Clamp(k.L, .02f, 2); k.A = Math.Clamp(k.A, .02f, 2);
            k.X = Math.Clamp(k.X, Math.Min(0, 1 - k.L), Math.Max(0, 1 - k.L)); k.Y = Math.Clamp(k.Y, Math.Min(0, 1 - k.A), Math.Max(0, 1 - k.A));   // sempre dentro do quadro
            k.Opacidade = Math.Clamp(k.Opacidade, 0, 100);
            return k;
        }).ToList();
        static object Js(Camada k) => new { id = k.Id, nome = k.Nome, fonte = k.Fonte, x = k.X, y = k.Y, l = k.L, a = k.A, preencher = k.Preencher, moldura = k.Moldura, opacidade = k.Opacidade, ligada = k.Ligada, atras = k.Atras, celular = k.Celular };

        CenaCfg Cena(string id) => Cfg.Cenas.FirstOrDefault(c => c.Id == id);

        void Comecar(string alvo, bool trocar, string forcar = null)
        {
            if (alvo == null || Cena(alvo) == null || alvo == Cfg.Programa || relTrans != null) return;
            de = Cfg.Programa; para = alvo;
            efeitoTrans = forcar ?? Cfg.Efeito; durTrans = Cfg.DuracaoMs;
            // o som acompanha a imagem: no corte troca rápido (sem estalo), na transição no mesmo tempo dela
            try { SomMudou?.Invoke(Cena(alvo).Som, efeitoTrans == "corte" ? 30 : durTrans); } catch (Exception e) { Registro.Erro("som da cena", e); }
            try { ProgramaTrocou?.Invoke(Cena(alvo)); } catch (Exception e) { Registro.Erro("cena no ar (OBS)", e); }   // (0.1.40) modo OBS
            if (efeitoTrans == "corte") Terminar(trocar);
            else { relTrans = Stopwatch.StartNew(); trocarNoFim = trocar; }
            Avisar();
        }
        bool trocarNoFim;
        void Terminar(bool trocar)
        {
            Cfg.Programa = para;
            if (trocar) Cfg.Preview = de;           // como nas mesas de corte: o que saiu do ar volta para o preview
            relTrans = null; de = para = null;
            Salvar();
            Registro.Info("no ar: " + Cena(Cfg.Programa)?.Nome);
        }

        // retrato das cenas para quem está fora da linha da mesa (o roteiro): id → (nome, fonte, estado), programa
        public volatile IReadOnlyDictionary<string, (string nome, string fonte, string estado)> Retrato = new Dictionary<string, (string, string, string)>();
        public volatile string ProgramaAtual, ParaAtual, PreviewAtual;

        void Avisar()
        {
            foreach (var c in CenasVisiveis()) if (c.Fonte != null && !c.Fonte.StartsWith("ndi:") && !c.Fonte.StartsWith("webcam:")) FontePara(c.Fonte);   // as leves já ficam prontas
            string Est(string spec) => fontes.TryGetValue(spec ?? "", out var f) ? f.Estado : "";
            var e = new
            {
                tipo = "estado",
                perfil = PerfilLocal.Atual, perfis = PerfilLocal.Nomes,   // (0.1.37)
                cenas = CenasVisiveis().Select(c => new
                {
                    id = c.Id, nome = c.Nome, fonte = c.Fonte, preencher = c.Preencher, estado = Est(c.Fonte), perfilCena = c.Perfil ?? "",
                    ret = c.Ret, semSobrepor = c.SemSobrepor,
                    camera = c.Camera ?? "", ptz = c.Ptz == null ? null : new { quando = c.Ptz.Quando, texto = c.Ptz.Texto() }, ptzFim = c.PtzFim == null ? null : new { quando = c.PtzFim.Quando, texto = c.PtzFim.Texto() }, movVel = c.MovVel, movVaiVolta = c.MovVaiVolta,rastreio = c.Rastreio ?? "", pessoa = c.Pessoa ?? "",
                    som = c.Som?.Select(s => new { tipo = s.Tipo, dispositivo = s.Dispositivo, nome = s.Nome, volumeDb = s.VolumeDb, ligada = s.Ligada }), camadas = (c.Camadas ?? new List<Camada>()).Select(Js), estCamadas = (c.Camadas ?? new List<Camada>()).Select(k => Est(k.Fonte))
                }),
                sobrepor = Cfg.Sobrepor.Select(Js), estSobrepor = Cfg.Sobrepor.Select(k => Est(k.Fonte)),
                marcas = new { brasao = File.Exists(Capa.Cfg.Marca1 ?? "") ? Capa.Cfg.Marca1 : null, pascom = File.Exists(Capa.Cfg.Marca2 ?? "") ? Capa.Cfg.Marca2 : null },
                preview = Cfg.Preview, programa = Cfg.Programa, efeito = Cfg.Efeito, duracao = Cfg.DuracaoMs,
                emTransicao = relTrans != null, para, miniaturas = Cfg.Miniaturas,
                saida = Cfg.Largura + "x" + Cfg.Altura + " " + Cfg.Qps + " q/s"
            };
            Retrato = Cfg.Cenas.ToDictionary(c => c.Id, c => (c.Nome, c.Fonte, fontes.TryGetValue(c.Fonte ?? "", out var f) ? f.Estado : ""));
            ProgramaAtual = Cfg.Programa; ParaAtual = para; PreviewAtual = Cfg.Preview;
            EstadoMudou?.Invoke(JsonSerializer.Serialize(e));
        }

        // ---------- desenho ----------
        Fonte FontePara(string spec)
        {
            spec ??= "barras";
            if (!fontes.TryGetValue(spec, out var f))
            {
                f = spec == "barras" ? new FonteBarras(Cfg.Largura, Cfg.Altura)
                  : spec.StartsWith("selo:") ? new FonteSelo(spec.Substring(5))
                  : spec.StartsWith("fundo:") ? new FonteFundo(spec.Substring(6), Cfg.Largura, Cfg.Altura)
                  : spec.StartsWith("video:") ? new FonteVideo(spec.Substring(6), Cfg.Largura, Cfg.Altura, Cfg.Qps)
                  : spec.StartsWith("webcam:") ? new FonteWebcam(spec.Substring(7), Cfg.Largura, Cfg.Altura, Cfg.Qps)
                  : spec.StartsWith("capa:") ? new FonteCapa(spec.Substring(5), Cfg.Largura, Cfg.Altura)
                  : spec.StartsWith("recorte:") ? new FonteRecorte(spec, s => { var fc = FontePara(s); return (fc, Ler(fc)); })   // (0.1.33) 🌄 fundo atrás de mim
                  : spec.StartsWith("pedaco:") ? new FontePedaco(spec, s => { var fc = FontePara(s); return (fc, Ler(fc)); })   // (0.1.40) 🎙 um quadrinho da reunião
                  : Fonte.Criar(spec);
                fontes[spec] = f;
            }
            return f;
        }
        void LimparFontes()
        {
            var vis = CenasVisiveis();   // (0.1.37) as cenas de outro perfil não abrem câmeras
            var usadas = new HashSet<string>(vis.Select(c => c.Fonte ?? "barras")
                .Concat(vis.SelectMany(c => c.Camadas ?? new List<Camada>()).Select(k => k.Fonte))
                .Concat(Cfg.Sobrepor.Select(k => k.Fonte))
                .SelectMany(s => s != null && (s.StartsWith("recorte:") || s.StartsWith("pedaco:")) && s.Contains('|') ? new[] { s, s.Substring(s.IndexOf('|') + 1) } : new[] { s }));   // a câmera de dentro do recorte / do pedaço
            foreach (var k in fontes.Keys.Where(k => !usadas.Contains(k)).ToList())
            {
                var fk = fontes[k];
                lidas.Remove(fk); pms.Remove(fk); placa?.Esquecer(fk);
                foreach (var a in ampliados.Keys.Where(x => x.f == fk).ToList()) ampliados.Remove(a);
                fk.Dispose(); fontes.Remove(k);
            }
        }

        readonly Dictionary<Fonte, (long n, Imagem img)> lidas = new Dictionary<Fonte, (long, Imagem)>();
        readonly Dictionary<Fonte, (long seq, Imagem img)> pms = new Dictionary<Fonte, (long, Imagem)>();   // cópia pré-multiplicada (fontes com alfa)
        long quadroAtual;

        Imagem Ler(Fonte f)   // cada fonte é lida uma vez por quadro
        {
            if (!lidas.TryGetValue(f, out var lida) || lida.n != quadroAtual) { lida = (quadroAtual, f.Atual()); lidas[f] = lida; }
            return lida.img;
        }
        Imagem PreMultiplicada(Fonte f, Imagem img)
        {
            if (pms.TryGetValue(f, out var p) && p.seq == f.Seq && p.img.L == img.L && p.img.A == img.A) return p.img;
            var pm = p.img ?? new Imagem(); pm.Garantir(img.L, img.A); pm.TemAlfa = true;
            Desenho.PreMultiplicar(img, pm);
            pms[f] = (f.Seq, pm);
            return pm;
        }

        // camadas que vão por cima da cena: as dela e, se for o caso, as de "em todas as cenas"
        List<Camada> Extras(CenaCfg c)
        {
            var l = (c.Camadas ?? new List<Camada>()).Where(k => k.Ligada).ToList();
            if (!c.SemSobrepor && !(c.Fonte ?? "").StartsWith("capa:")) l.AddRange(Cfg.Sobrepor.Where(k => k.Ligada));
            return l;
        }
        // (0.1.44) tamanho em que a cena está sendo montada agora: o da saída (programa) ou o do monitor/miniatura
        int dL = 1920, dA = 1080;
        System.Drawing.Rectangle Ret(float x, float y, float l, float a) =>
            new System.Drawing.Rectangle((int)Math.Round(x * dL), (int)Math.Round(y * dA), Math.Max(1, (int)Math.Round(l * dL)), Math.Max(1, (int)Math.Round(a * dA)));

        // a imagem da cena já no tamanho de saída (só redesenha se alguma fonte mudou)
        Imagem Desenhar(string id) => Desenhar(id, Cfg.Largura, Cfg.Altura, desenhadas);

        // (0.1.44) prévia e miniaturas montadas já pequenas (640×360 / 192×108). Antes a cena da prévia era montada inteira em
        // 1080p só para ser reduzida ao monitor da tela — no i3 da igreja era uma segunda cena inteira a cada 2 quadros.
        // O programa continua no tamanho da saída; se a prévia é a mesma cena do programa, usa a imagem dele (de graça).
        readonly Dictionary<string, Desenhada> pequenas = new Dictionary<string, Desenhada>();
        Imagem DesenharPequena(string id, int L, int A) => Desenhar(id, L, A, pequenas, "@" + L);

        Imagem Desenhar(string id, int L, int A, Dictionary<string, Desenhada> cache, string sufixo = "")
        {
            var c = Cena(id);
            if (c == null) return preto;
            dL = L; dA = A;
            var f = FontePara(c.Fonte);
            var img = Ler(f);
            if (!cache.TryGetValue(id + sufixo, out var d)) cache[id + sufixo] = d = new Desenhada { img = new Imagem(L, A) };
            var extras = Extras(c);
            if (extras.Count == 0 && c.Ret == null)
            {
                if (d.composta || d.seq != f.Seq || d.fonte != f || d.preencher != c.Preencher || d.img.L != L)
                {
                    d.img.Garantir(L, A);
                    // (0.1.45) do mesmo tamanho é só copiar (o processador faz de graça); ampliar/reduzir vai para a placa
                    bool feitoNaPlaca = (img.L != L || img.A != A) && NaPlaca(() =>
                    {
                        placa.Comecar(L, A);
                        placa.Desenhar(f, img, f.Seq, false, Ret(0, 0, 1, 1), c.Preencher, 256, false);
                        placa.Terminar(d.img, d);
                    });
                    if (!feitoNaPlaca) Desenho.Ajustar(img, d.img, c.Preencher);
                    d.seq = f.Seq; d.fonte = f; d.preencher = c.Preencher; d.composta = false;
                }
                return d.img;
            }
            // com camadas: redesenha quando qualquer uma das fontes muda ou quando as camadas são editadas
            var h = new HashCode(); h.Add(verCamadas); h.Add(f); h.Add(f.Seq); h.Add(c.Preencher);
            var fs = new List<(Camada k, Fonte f)>();
            foreach (var k in extras) { var fk = FontePara(k.Fonte); Ler(fk); fs.Add((k, fk)); h.Add(fk); h.Add(fk.Seq); h.Add(fk.Estado); }   // ler já aqui: a câmera NDI só procura a fonte quando é lida
            int chave = h.ToHashCode();
            if (d.composta && d.chave == chave && d.img.L == L) return d.img;
            d.img.Garantir(L, A);
            // ordem: as camadas de trás (fundo), a principal, as da frente
            bool temAtras = fs.Exists(x => x.k.Atras);
            // (0.1.45) na placa de vídeo, na mesma ordem e com as mesmas contas (a moldura de celular continua no processador)
            if (!fs.Exists(x => x.k.Celular) && NaPlaca(() =>
            {
                placa.Comecar(L, A);
                foreach (var (k, fk) in fs) if (k.Atras) CamadaNaPlaca(k, fk);
                if (c.Ret == null && !temAtras) placa.Desenhar(f, img, f.Seq, false, Ret(0, 0, 1, 1), c.Preencher, 256, false);
                else
                {
                    var bi = img.TemAlfa ? PreMultiplicada(f, img) : img;
                    placa.Desenhar(f, bi, f.Seq, img.TemAlfa, c.Ret == null ? Ret(0, 0, 1, 1) : Ret(c.Ret[0], c.Ret[1], c.Ret[2], c.Ret[3]), c.Preencher, 256, img.TemAlfa);
                }
                foreach (var (k, fk) in fs) if (!k.Atras) CamadaNaPlaca(k, fk);
                placa.Terminar(d.img, d);
            }))
            {
                d.chave = chave; d.composta = true; d.seq = -1;
                return d.img;
            }
            if (c.Ret == null && !temAtras) Desenho.Ajustar(img, d.img, c.Preencher);
            else
            {
                Desenho.Preto(d.img);
                foreach (var (k, fk) in fs) if (k.Atras) Camada(d.img, k, fk);
                var bi = img.TemAlfa ? PreMultiplicada(f, img) : img;     // letras do MiguelAngelus como principal: o fundo aparece por trás
                Desenho.AjustarEm(bi, d.img, c.Ret == null ? Ret(0, 0, 1, 1) : Ret(c.Ret[0], c.Ret[1], c.Ret[2], c.Ret[3]), c.Preencher, 256);
            }
            foreach (var (k, fk) in fs) if (!k.Atras) Camada(d.img, k, fk);
            d.chave = chave; d.composta = true; d.seq = -1;
            return d.img;
        }
        // fundo já ampliado para o tamanho da caixa: só é refeito quando o fundo muda (a luz suave anda a 15 q/s)
        // (0.1.44) um por fonte E tamanho: a prévia pequena e o programa usam o mesmo fundo sem refazer um ao outro a cada quadro
        readonly Dictionary<(Fonte f, int w, int h), (long seq, Imagem img)> ampliados = new Dictionary<(Fonte, int, int), (long, Imagem)>();
        // (0.1.45) a mesma camada, desenhada na placa (o fundo não precisa ser ampliado antes: a placa amplia na hora)
        void CamadaNaPlaca(Camada k, Fonte fk)
        {
            if (fk.Estado != "ok") return;
            var ik = Ler(fk);
            bool alfa = ik.TemAlfa;
            if (alfa) ik = PreMultiplicada(fk, ik);
            var feito = placa.Desenhar(fk, ik, fk.Seq, alfa, Ret(k.X, k.Y, k.L, k.A), k.Preencher, (int)Math.Round(k.Opacidade * 2.56), alfa);
            if (k.Moldura && !feito.IsEmpty) placa.Moldura(feito, Math.Max(dL < 800 ? 1 : 2, dL / 480));
        }
        void Camada(Imagem destino, Camada k, Fonte fk)
        {
            if (fk.Estado != "ok") return;                             // câmera ainda procurando: não desenha uma caixa preta
            var ik = Ler(fk);
            var rr = Ret(k.X, k.Y, k.L, k.A);
            bool preencher = k.Preencher;
            if (k.Celular)
            {
                // (0.1.33) a caixa é o aparelho inteiro, na proporção de um celular de 6,1" (70,6 × 146,6 mm);
                // a tela fica dentro, com a borda fina, e a imagem cobre a tela toda
                float prop = 70.6f / 146.6f, bw = rr.Width, bh = rr.Height;
                if (bw / bh > prop) bw = bh * prop; else bh = bw / prop;
                float t = bw * 0.034f, bx = rr.X + (rr.Width - bw) / 2, by = rr.Y + (rr.Height - bh) / 2;
                rr = new System.Drawing.Rectangle((int)Math.Round(bx + t), (int)Math.Round(by + t), (int)Math.Round(bw - 2 * t), (int)Math.Round(bh - 2 * t));
                preencher = true;
            }
            if (fk is FonteFundo && !ik.TemAlfa && (ik.L != rr.Width || ik.A != rr.Height))
            {
                var chaveA = (fk, rr.Width, rr.Height);
                if (!ampliados.TryGetValue(chaveA, out var am) || am.seq != fk.Seq)
                {
                    var im = am.img ?? new Imagem(); im.Garantir(rr.Width, rr.Height);
                    Desenho.Ajustar(ik, im, true);
                    ampliados[chaveA] = am = (fk.Seq, im);
                }
                ik = am.img;
            }
            if (ik.TemAlfa) ik = PreMultiplicada(fk, ik);
            var antes = k.Celular ? Desenho.Copiar(destino, rr) : null;   // para recortar os cantos redondos da tela
            var feito = Desenho.AjustarEm(ik, destino, rr, preencher, (int)Math.Round(k.Opacidade * 2.56));
            if (k.Celular) Desenho.Celular(destino, rr, antes);
            else if (k.Moldura && !feito.IsEmpty) Desenho.Moldura(destino, feito, Math.Max(dL < 800 ? 1 : 2, dL / 480));
        }

        unsafe void Rodar()
        {
            saida = new Imagem(Cfg.Largura, Cfg.Altura);
            preto = new Imagem(Cfg.Largura, Cfg.Altura); Desenho.Preto(preto);
            // (0.1.45) a placa de vídeo é aberta e usada só nesta linha (o Direct3D não gosta de ser chamado de várias)
            if (Environment.GetEnvironmentVariable("CAST_MONTAGEM") is string forcar && forcar != "" ? forcar != "processador" : MontagemDoPerfil(PerfilLocal.Atual) == "placa")
            {
                placa = Placa.Abrir();
                MontagemAgora = placa != null ? "placa: " + placa.Nome : "processador (a placa não abriu)";
            }
            else Registro.Info("mesa: cenas montadas no processador (escolhido nos Ajustes)");
            Avisar();
            var relogio = Stopwatch.StartNew();
            double intervalo = 1000.0 / Cfg.Qps, proximo = 0;
            long n = 0; int contQps = 0; var relQps = Stopwatch.StartNew(); double somaMs = 0;
            string ultimoEstadoFontes = "";
            while (rodando)
            {
                double agora = relogio.Elapsed.TotalMilliseconds;
                if (agora < proximo) { Thread.Sleep(Math.Max(0, (int)(proximo - agora) - 1)); continue; }
                if (agora - proximo > intervalo * 3) { Atrasos++; proximo = agora; }      // atrasou muito: não tenta recuperar
                proximo += intervalo;
                var ini = relogio.Elapsed.TotalMilliseconds;
                quadroAtual = n; if (placa != null) placa.Quadro = n;
                try
                {
                    while (comandos.TryDequeue(out var a)) a();

                    // vídeos: toca quando a cena dele está no programa (ou entrando/saindo numa transição)
                    foreach (var f in fontes.Values)
                        if (f is FonteVideo v)
                            v.NoAr(Cfg.Cenas.Any(c => c.Fonte == v.Spec && (c.Id == Cfg.Programa || c.Id == para || c.Id == de)));

                    // programa (com a transição, se houver)
                    Imagem pg;
                    if (relTrans != null)
                    {
                        double t = Math.Min(1, relTrans.Elapsed.TotalMilliseconds / durTrans);
                        var a = Desenhar(de); var b = Desenhar(para);
                        if (efeitoTrans == "pagina") Desenho.VirarPagina(a, b, saida, t); else Desenho.Esmaecer(a, b, saida, t);
                        pg = saida;
                        if (t >= 1) { Terminar(trocarNoFim); Avisar(); }
                    }
                    else pg = Desenhar(Cfg.Programa);
                    QuadroDeSaida?.Invoke(pg);
                    if (medir && n == 150) FotoDeTeste(pg, "programa");

                    // monitores a cada 2 quadros (15 q/s bastam para a tela)
                    // (0.1.35) janela principal minimizada: não desenha prévia nem miniaturas (no teste do Meet de 15/12 a tela pesava ~24%)
                    if (TelaOculta) { }
                    // (0.1.37) alívio: a prévia (uma 2ª cena inteira montada) e as miniaturas param; o programa segue na tela, mais devagar.
                    // Se a prévia é a mesma cena do programa, ela sai de graça (a imagem já está pronta).
                    else if (Aliviar)
                    {
                        if (n % 4 == 0 && Monitores != IntPtr.Zero)
                        {
                            if (Cfg.Preview == Cfg.Programa && relTrans == null) Desenho.Monitor(pg, (byte*)Monitores, ML, MA);
                            Desenho.Monitor(pg, (byte*)Monitores + ML * MA * 4, ML, MA);
                            MonitoresProntos?.Invoke(n);
                        }
                    }
                    else if (n % 2 == 0 && Monitores != IntPtr.Zero)
                    {
                        var pv = Cfg.Preview == Cfg.Programa && relTrans == null ? pg : DesenharPequena(Cfg.Preview, ML, MA);   // (0.1.44)
                        if (medir && n == 150) FotoDeTeste(pv, "previa");
                        Desenho.Monitor(pv, (byte*)Monitores, ML, MA);
                        Desenho.Monitor(pg, (byte*)Monitores + ML * MA * 4, ML, MA);
                        MonitoresProntos?.Invoke(n);
                    }
                    // (0.1.9) miniaturas: nos quadros em que os monitores não são desenhados, duas cenas por vez
                    // (com 10 cenas, cada uma se atualiza 3 vezes por segundo); desligadas nos Ajustes, nada é feito
                    else if (Cfg.Miniaturas && Monitores != IntPtr.Zero && relTrans == null)
                    {
                        var visM = CenasVisiveis(); int total = Math.Min(visM.Count, MiniMax);
                        for (int k = 0; k < Math.Min(2, total); k++)
                        {
                            int i = proxMini++ % total;
                            var c = visM[i];
                            // (0.1.44) a do programa sai da imagem pronta; as outras são montadas já pequenas (o dobro, para a média de 4 pontos)
                            var img = c.Id == Cfg.Programa ? pg : DesenharPequena(c.Id, MiniL * 2, MiniA * 2);
                            Desenho.Miniatura(img,(byte*)Monitores + ML * MA * 4 * 2 + i * MiniL * MiniA * 4, MiniL, MiniA);
                        }
                        if (proxMini > 1_000_000) proxMini = 0;
                    }

                    // cenas de câmera mudando de estado (procurando → ok): avisa a tela
                    var est = string.Join("|", fontes.Values.Select(f => f.Estado));
                    if (est != ultimoEstadoFontes) { ultimoEstadoFontes = est; Avisar(); }
                }
                catch (Exception e) { Registro.Erro("mesa", e); Thread.Sleep(50); }
                n++; contQps++; somaMs += relogio.Elapsed.TotalMilliseconds - ini;
                if (relQps.ElapsedMilliseconds >= 1000)
                {
                    QpsReal = contQps * 1000.0 / relQps.ElapsedMilliseconds; MsQuadro = somaMs / Math.Max(1, contQps);
                    if (medir && ++segMedidos % 5 == 0) Registro.Info($"medição: mesa {QpsReal:0.0} q/s, {MsQuadro:0.0} ms por quadro ({MontagemAgora})");
                    contQps = 0; somaMs = 0; relQps.Restart();
                }
            }
            try { placa?.Dispose(); } catch { }
            placa = null;
        }

        public void Dispose()
        {
            rodando = false; laco.Join(1500);
            foreach (var f in fontes.Values) f.Dispose();
        }
    }
}
