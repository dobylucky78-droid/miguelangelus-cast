// (0.1.36) 🎙 Podcast — fase 1 (item 32a do backlog): uma área do Cast só para podcast/entrevista, longe das cenas da igreja.
// Guarda o programa (nome, episódio, cor, fundo), as pessoas (nome, função e câmera), a pauta (assuntos com minutos) e o
// andamento (assunto atual, começo do episódio e do assunto), em podcast.json. As telas são desenhadas aqui:
//   "podcast:abertura" / "podcast:volta" / "podcast:fim"  → telas cheias (abertura, "já voltamos", encerramento)
//   "podcast:nome:N"   → o nome na tela da pessoa N (faixa com fundo transparente)
//   "podcast:assunto"  → o assunto da pauta que está correndo (some quando não há assunto)
// As cenas (id "pod-…") são montadas pela Mesa (PodcastMontar), do mesmo jeito que as do 🎓 Treinamento.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MiguelAngelusCast.Motor
{
    public sealed class PodPessoa
    {
        public string Nome { get; set; } = "";
        public string Funcao { get; set; } = "";
        public string Camera { get; set; } = "";
        // (0.1.40, backlog 32b) convidado de longe: o pedaço da imagem da câmera/janela que é dele ("x,y,l,a"; vazio = inteira)
        public string Pedaco { get; set; } = "";
    }

    public sealed class PodAssunto
    {
        public string Titulo { get; set; } = "";
        public int Min { get; set; } = 5;
    }

    public sealed class PodcastCfg
    {
        public string Programa { get; set; } = "Podcast da Pascom";
        public string Episodio { get; set; } = "";
        public string Cor { get; set; } = "#14213d";
        public string Fundo { get; set; } = "";                 // imagem de fundo das telas (opcional)
        public string Despedida { get; set; } = "Obrigado por ouvir!";
        public string Proximo { get; set; } = "";               // "Próximo episódio: sexta, 20h"
        public string VideoAbertura { get; set; } = "";         // vinheta (com música) antes da abertura
        public string VideoEncerramento { get; set; } = "";
        public bool Nomes { get; set; } = true;
        public bool Assunto { get; set; } = true;
        public bool Logo { get; set; } = true;
        // (0.1.40, backlog 32b) o som da reunião (Meet/Teams/Zoom): "loop:<saída>" (o som do computador) ou uma entrada; vazio = nenhum
        public string SomReuniao { get; set; } = "";
        public List<PodPessoa> Pessoas { get; set; } = new();
        public List<PodAssunto> Pauta { get; set; } = new();
    }

    public static class Podcast
    {
        sealed class Arq
        {
            public PodcastCfg Cfg { get; set; } = new();
            public int Atual { get; set; } = -1;
            public DateTime? InicioEpisodio { get; set; }
            public DateTime? InicioAssunto { get; set; }
        }
        public const int MaxPessoas = 4;
        static readonly string arquivo = Path.Combine(Program.PastaDados, "podcast.json");
        static readonly object trava = new();
        static readonly Arq a = Ler();
        static volatile int versao = 1;
        public static int Versao => versao;
        public static event Action Mudou;

        static Arq Ler()
        {
            try { if (File.Exists(arquivo)) return Normalizar(JsonSerializer.Deserialize<Arq>(File.ReadAllText(arquivo)) ?? new Arq()); } catch { }
            return new Arq();
        }
        static Arq Normalizar(Arq x)
        {
            x.Cfg ??= new PodcastCfg();
            x.Cfg.Pessoas = (x.Cfg.Pessoas ?? new()).Where(p => p != null).Take(MaxPessoas).ToList();
            x.Cfg.Pauta = (x.Cfg.Pauta ?? new()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Titulo)).Take(40).ToList();
            foreach (var p in x.Cfg.Pauta) p.Min = Math.Clamp(p.Min, 0, 600);
            if (x.Atual >= x.Cfg.Pauta.Count) x.Atual = x.Cfg.Pauta.Count - 1;
            return x;
        }
        static void Gravar()
        {
            versao++;
            try { lock (trava) File.WriteAllText(arquivo, JsonSerializer.Serialize(a, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception e) { Registro.Erro("gravar podcast.json", e); }
            try { Mudou?.Invoke(); } catch (Exception e) { Registro.Erro("podcast: aviso", e); }
        }

        public static PodcastCfg Cfg => a.Cfg;
        public static int Atual => a.Atual;
        public static string AssuntoAtual => a.Atual >= 0 && a.Atual < a.Cfg.Pauta.Count ? a.Cfg.Pauta[a.Atual].Titulo : "";

        public static void Definir(PodcastCfg nova)
        {
            var antigo = AssuntoAtual;
            a.Cfg = nova ?? new PodcastCfg(); Normalizar(a);
            // a pauta mudou: o assunto que estava correndo continua (se ainda existir)
            var i = a.Cfg.Pauta.FindIndex(p => p.Titulo == antigo);
            if (!string.IsNullOrEmpty(antigo) && i >= 0) a.Atual = i;
            Gravar();
        }
        public static void Ligar(string qual, bool sim)
        {
            if (qual == "nomes") a.Cfg.Nomes = sim; else if (qual == "assunto") a.Cfg.Assunto = sim; else if (qual == "logo") a.Cfg.Logo = sim;
            Gravar();
        }
        /// <summary>Começa o episódio: zera os relógios e põe o 1º assunto (se houver pauta).</summary>
        public static void Comecar()
        {
            a.InicioEpisodio = DateTime.Now; a.Atual = a.Cfg.Pauta.Count > 0 ? 0 : -1; a.InicioAssunto = a.Atual >= 0 ? DateTime.Now : null;
            Registro.Info("podcast: episódio começou" + (a.Cfg.Episodio != "" ? " — " + a.Cfg.Episodio : ""));
            Gravar();
        }
        public static void Encerrar() { a.Atual = -1; a.InicioAssunto = null; Gravar(); }
        public static void Ir(int i)
        {
            i = Math.Clamp(i, -1, a.Cfg.Pauta.Count - 1);
            if (i == a.Atual) return;
            a.Atual = i; a.InicioAssunto = i >= 0 ? DateTime.Now : null;
            a.InicioEpisodio ??= DateTime.Now;
            Registro.Info("podcast: assunto " + (i >= 0 ? (i + 1) + " — " + a.Cfg.Pauta[i].Titulo : "escondido"));
            Gravar();
        }
        public static void Proximo() => Ir(Math.Min(a.Atual + 1, a.Cfg.Pauta.Count - 1));
        public static void Anterior() => Ir(Math.Max(a.Atual - 1, -1));

        static long Ms(DateTime? t) => t == null ? 0 : (long)(t.Value.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds;
        public static object Info() => new
        {
            tipo = "podcast", cfg = a.Cfg, atual = a.Atual,
            inicioEpisodio = Ms(a.InicioEpisodio), inicioAssunto = Ms(a.InicioAssunto),
            agora = Ms(DateTime.Now)
        };

        // ---------- desenho ----------
        public const int NomeL = 760, NomeA = 150, AssL = 1400, AssA = 110;
        internal static Color CorBase(string s)
        {
            try { if (!string.IsNullOrWhiteSpace(s)) return ColorTranslator.FromHtml(s.Trim()); } catch { }
            return Color.FromArgb(20, 33, 61);
        }
        static Color Escurecer(Color c, float f) => Color.FromArgb(c.A, (int)(c.R * f), (int)(c.G * f), (int)(c.B * f));
        static Color Clarear(Color c, float f) => Color.FromArgb(c.A, c.R + (int)((255 - c.R) * f), c.G + (int)((255 - c.G) * f), c.B + (int)((255 - c.B) * f));

        static Font Caber(Graphics g, string t, string familia, float tam, float min, FontStyle st, float larg)
        {
            var f = new Font(familia, tam, st, GraphicsUnit.Pixel);
            while (tam > min && g.MeasureString(t, f).Width > larg) { f.Dispose(); tam -= 2; f = new Font(familia, tam, st, GraphicsUnit.Pixel); }
            return f;
        }
        static void Centro(Graphics g, string t, Font f, Brush b, float y, float larg = 1920)
        {
            if (string.IsNullOrWhiteSpace(t)) return;
            var w = g.MeasureString(t, f).Width; g.DrawString(t, f, b, (larg - w) / 2, y);
        }

        /// <summary>Tela cheia 1920×1080: "abertura", "volta" (já voltamos) ou "fim".</summary>
        public static Bitmap Tela(string qual, string logo)
        {
            const int L = 1920, A = 1080;
            var c = a.Cfg; var cor = CorBase(c.Cor);
            var bmp = new Bitmap(L, A, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var tudo = new Rectangle(0, 0, L, A);
            using (var lg = new LinearGradientBrush(tudo, Clarear(cor, .12f), Escurecer(cor, .45f), 60f)) g.FillRectangle(lg, tudo);
            if (!string.IsNullOrWhiteSpace(c.Fundo) && File.Exists(c.Fundo))
                try
                {
                    using var foto = new Bitmap(c.Fundo);
                    float esc = Math.Max((float)L / foto.Width, (float)A / foto.Height), w = foto.Width * esc, h = foto.Height * esc;
                    g.DrawImage(foto, (L - w) / 2, (A - h) / 2, w, h);
                    using var veu = new SolidBrush(Color.FromArgb(150, Escurecer(cor, .35f))); g.FillRectangle(veu, tudo);
                }
                catch (Exception e) { Registro.Erro("podcast: fundo", e); }
            // ondas de som discretas (o "jeito de podcast")
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 6) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                var rnd = new Random(7);
                for (int i = 0; i < 64; i++)
                {
                    float x = 60 + i * 28.5f, h = 30 + (float)(Math.Abs(Math.Sin(i * .45)) * 110) + rnd.Next(0, 40);
                    g.DrawLine(pen, x, A - 120 - h / 2, x, A - 120 + h / 2);
                }
            }
            if (c.Logo && !string.IsNullOrWhiteSpace(logo) && File.Exists(logo))
                try { using var lo = new Bitmap(logo); float h = 120, w = lo.Width * h / lo.Height; g.DrawImage(lo, 70, 60, w, h); }
                catch (Exception e) { Registro.Erro("podcast: logo", e); }

            using var branco = new SolidBrush(Color.White);
            using var suave = new SolidBrush(Color.FromArgb(215, 255, 255, 255));
            using var acento = new SolidBrush(Clarear(cor, .55f));
            var prog = string.IsNullOrWhiteSpace(c.Programa) ? "Podcast" : c.Programa.Trim();
            if (qual == "volta")
            {
                using var f1 = new Font("Segoe UI", 44, FontStyle.Bold, GraphicsUnit.Pixel); Centro(g, prog.ToUpperInvariant(), f1, acento, 330);
                using var f2 = Caber(g, "Já voltamos!", "Georgia", 150, 80, FontStyle.Bold, L - 200); Centro(g, "Já voltamos!", f2, branco, 410);
                using var f3 = new Font("Segoe UI", 40, FontStyle.Regular, GraphicsUnit.Pixel); Centro(g, "Fique com a gente", f3, suave, 620);
            }
            else if (qual == "fim")
            {
                var desp = string.IsNullOrWhiteSpace(c.Despedida) ? "Obrigado por ouvir!" : c.Despedida.Trim();
                using var f1 = new Font("Segoe UI", 44, FontStyle.Bold, GraphicsUnit.Pixel); Centro(g, prog.ToUpperInvariant(), f1, acento, 300);
                using var f2 = Caber(g, desp, "Georgia", 120, 60, FontStyle.Bold, L - 200); Centro(g, desp, f2, branco, 380);
                if (!string.IsNullOrWhiteSpace(c.Proximo)) { using var f3 = Caber(g, c.Proximo.Trim(), "Segoe UI", 48, 30, FontStyle.Regular, L - 300); Centro(g, c.Proximo.Trim(), f3, suave, 580); }
            }
            else
            {
                using var f0 = new Font("Segoe UI", 40, FontStyle.Bold, GraphicsUnit.Pixel); Centro(g, "PODCAST", f0, acento, 250);
                using var f1 = Caber(g, prog, "Georgia", 130, 64, FontStyle.Bold, L - 200); Centro(g, prog, f1, branco, 320);
                if (!string.IsNullOrWhiteSpace(c.Episodio)) { using var f2 = Caber(g, c.Episodio.Trim(), "Segoe UI", 64, 34, FontStyle.Regular, L - 260); Centro(g, c.Episodio.Trim(), f2, suave, 500); }
                var nomes = c.Pessoas.Select(p => p.Nome?.Trim()).Where(n => !string.IsNullOrEmpty(n)).ToList();
                if (nomes.Count > 0)
                {
                    var t = "com " + (nomes.Count == 1 ? nomes[0] : string.Join(", ", nomes.Take(nomes.Count - 1)) + " e " + nomes[^1]);
                    using var f3 = Caber(g, t, "Segoe UI", 44, 28, FontStyle.Italic, L - 300); Centro(g, t, f3, suave, 620);
                }
            }
            return bmp;
        }

        /// <summary>Nome na tela (760×150, fundo transparente): faixa escura com a barra na cor do programa.</summary>
        public static Bitmap Nome(int n)
        {
            var bmp = new Bitmap(NomeL, NomeA, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            var p = n >= 1 && n <= a.Cfg.Pessoas.Count ? a.Cfg.Pessoas[n - 1] : null;
            if (p == null || string.IsNullOrWhiteSpace(p.Nome)) return bmp;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var cor = CorBase(a.Cfg.Cor);
            using var fn = Caber(g, p.Nome.Trim(), "Segoe UI", 58, 30, FontStyle.Bold, NomeL - 80);
            var funcao = (p.Funcao ?? "").Trim();
            using var ff = Caber(g, funcao, "Segoe UI", 34, 22, FontStyle.Regular, NomeL - 80);
            float larg = Math.Max(g.MeasureString(p.Nome.Trim(), fn).Width, funcao == "" ? 0 : g.MeasureString(funcao, ff).Width) + 90;
            larg = Math.Min(NomeL - 8, Math.Max(300, larg));
            var caixa = new RectangleF(4, 8, larg, NomeA - 16);
            using (var sombra = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(sombra, caixa.X + 6, caixa.Y + 6, caixa.Width, caixa.Height);
            using (var fundo = new SolidBrush(Color.FromArgb(225, 16, 18, 26))) g.FillRectangle(fundo, caixa);
            using (var barra = new SolidBrush(Clarear(cor, .35f))) g.FillRectangle(barra, caixa.X, caixa.Y, 16, caixa.Height);
            using var bn = new SolidBrush(Color.White);
            using var bf = new SolidBrush(Clarear(cor, .65f));
            float y = funcao == "" ? caixa.Y + (caixa.Height - fn.Height) / 2 : caixa.Y + 10;
            g.DrawString(p.Nome.Trim(), fn, bn, caixa.X + 42, y);
            if (funcao != "") g.DrawString(funcao, ff, bf, caixa.X + 44, caixa.Y + 10 + fn.Height - 4);
            return bmp;
        }

        /// <summary>O assunto atual (1400×110, fundo transparente); sem assunto, fica vazio.</summary>
        public static Bitmap AssuntoTarja()
        {
            var bmp = new Bitmap(AssL, AssA, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            var t = AssuntoAtual.Trim();
            if (t == "") return bmp;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var cor = CorBase(a.Cfg.Cor);
            using var fr = new Font("Segoe UI", 28, FontStyle.Bold, GraphicsUnit.Pixel);
            const string rot = "ASSUNTO";
            float wr = g.MeasureString(rot, fr).Width + 36;
            using var ft = Caber(g, t, "Segoe UI", 50, 28, FontStyle.Bold, AssL - wr - 60);
            float larg = Math.Min(AssL - 8, wr + g.MeasureString(t, ft).Width + 50);
            var caixa = new RectangleF(4, 10, larg, AssA - 20);
            using (var fundo = new SolidBrush(Color.FromArgb(225, 16, 18, 26))) g.FillRectangle(fundo, caixa);
            using (var cr = new SolidBrush(Clarear(cor, .3f))) g.FillRectangle(cr, caixa.X, caixa.Y, wr, caixa.Height);
            using var bb = new SolidBrush(Color.White);
            g.DrawString(rot, fr, bb, caixa.X + 18, caixa.Y + (caixa.Height - fr.Height) / 2);
            g.DrawString(t, ft, bb, caixa.X + wr + 22, caixa.Y + (caixa.Height - ft.Height) / 2);
            return bmp;
        }
    }

    // As telas e faixas do Podcast como fonte da Mesa (redesenha só quando o podcast muda)
    public sealed class FontePodcast : Fonte
    {
        readonly string qual; readonly Imagem img = new Imagem(16, 9); int desenhada = -1;
        public static string Logo;   // brasão + logo da Pascom (o mesmo PNG do 🎓 Treinamento), posto pela Mesa ao montar
        public FontePodcast(string qual) { this.qual = qual; Spec = "podcast:" + qual; Estado = "ok"; }

        public override Imagem Atual()
        {
            if (desenhada == Podcast.Versao) return img;
            desenhada = Podcast.Versao;
            try
            {
                Bitmap bmp;
                if (qual.StartsWith("nome:")) bmp = Podcast.Nome(int.TryParse(qual.Substring(5), out var n) ? n : 0);
                else if (qual == "assunto") bmp = Podcast.AssuntoTarja();
                else bmp = Podcast.Tela(qual, Logo);
                using (bmp) FonteImagem.Carregar(bmp, img);
                img.TemAlfa = qual.StartsWith("nome:") || qual == "assunto";
                Seq++;
            }
            catch (Exception e) { Registro.Erro("podcast: desenhar " + qual, e); }
            return img;
        }
    }
}
