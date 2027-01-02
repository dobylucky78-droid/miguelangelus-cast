// (1.0.1) 🎶 Músicos no canto (pedido da Missa de 27/12/2026): em todo canto o Cast vai sozinho para a cena dos Músicos
// e, quando volta a fala, volta para a cena que estava no ar.
// Como sabe se é canto ou fala (do melhor para o mais simples):
//  1) pela MESA (Ui24R conectada, medidores chegando): um canal de VOZ do ministério aberto e com som = canto;
//     um canal de FALA (padre, ambão…) com som e nenhum cantor = fala. O papel de cada canal é o mesmo da mistura
//     canal a canal (pelo nome na mesa, ou o escolhido em Ajustes › Som).
//  2) pelo SOM da live (sem mesa): nos últimos 4 s, a fala tem muitas pausas (25–34% na Missa de 27/12) e o canto
//     quase nenhuma (0–4%). Pausa = pedaço de 50 ms 15 dB abaixo do nível forte da janela.
//  + o ROTEIRO do MiguelAngelus (com "Seguir o MiguelAngelus"): só vai aos Músicos se o item no telão for um canto, e
//    volta se o telão sair do canto.
// Cuidados: espera o canto durar "Espera" s antes de trocar e a fala durar "Voltar" s antes de voltar (não pisca);
// silêncio não troca nada (entre as estrofes); nunca sai da capa (Tela de espera, Abertura, Encerramento);
// se alguém trocar a cena à mão, o automático respeita e só volta a agir depois da próxima fala.
// Modos: desligado (de fábrica) · só mostrar o que faria · automático.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MiguelAngelusCast.Motor
{
    public sealed class MusicosCfg
    {
        public string Modo { get; set; } = "desligado";     // desligado | simular | automatico
        public string Cena { get; set; } = "";              // id da cena dos Músicos
        public double Espera { get; set; } = 4;             // s de canto antes de ir aos Músicos
        public double Voltar { get; set; } = 5;             // s de fala antes de voltar
        public bool PeloRoteiro { get; set; } = true;       // com o MiguelAngelus: só nos itens de canto
        // (1.0.2) 2º ângulo: nos momentos em que o povo fica em pé (e tapa a cantora na câmera de sempre), outra cena.
        // Só vale seguindo o MiguelAngelus (é ele que diz o momento do canto: "Entrada", "Santo"…).
        public string Cena2 { get; set; } = "";             // "" = sem 2º ângulo
        public List<string> Momentos2 { get; set; } = new List<string>(MomentosEmPe);
        public static readonly string[] MomentosEmPe = { "Entrada", "Glória", "Aclamação ao Evangelho", "Santo", "Cordeiro", "Final" };
        public static readonly string[] MomentosTodos = { "Entrada", "Ato Penitencial", "Aspersão", "Glória", "Salmo", "Sequência", "Aclamação ao Evangelho",
            "Ofertório", "Santo", "Cordeiro", "Comunhão", "Ação de Graças", "Final", "Animação", "Mariano", "Ladainha", "Adoração" };
    }

    public sealed class Musicos
    {
        static readonly string arquivo = Path.Combine(Program.PastaDados, "musicos.json");
        readonly Som som; readonly MesaUi mesa;
        public MusicosCfg Cfg { get; private set; } = new MusicosCfg();

        // ----- som da live (linha do som): um valor em dB a cada 50 ms, guardados os últimos 4 s -----
        const int Bloco = Som.Taxa / 20, Janela = 80;   // 4 s
        readonly float[] dbs = new float[Janela]; int nDbs, posDbs; double acum; int acumN;
        readonly object trava = new object();

        // ----- estado -----
        public string Bruto { get; private set; } = "";          // canto | fala | silencio | "" (ainda não dá para dizer)
        public string Estado { get; private set; } = "";         // o que valeu depois da espera
        public string Fonte { get; private set; } = "";          // mesa | som
        public double Pausas { get; private set; } = double.NaN; // fração de pausas na janela (som)
        public string Situacao { get; private set; } = "";
        public string UltimaAcao { get; private set; } = "";
        public bool Pausado { get; private set; }                // ⏸ no Ao vivo (só nesta sessão)
        public string Angulo { get; private set; } = "";         // (1.0.2) "2º ângulo" quando o momento pede
        string brutoAntes = ""; DateTime brutoDesde = DateTime.MinValue;
        bool nosso; string voltarPara = "", mandei = ""; DateTime mandeiEm = DateTime.MinValue;
        bool esperaFala;                                          // troca à mão: espera a próxima fala para voltar a agir
        bool ouvindo;

        public Musicos(Som som, MesaUi mesa)
        {
            this.som = som; this.mesa = mesa;
            try { if (File.Exists(arquivo)) Cfg = JsonSerializer.Deserialize<MusicosCfg>(File.ReadAllText(arquivo)) ?? new MusicosCfg(); }
            catch (Exception e) { Registro.Erro("ler musicos.json", e); }
            AjustarOuvinte();
        }
        public void Salvar()
        {
            Cfg.Modo = Cfg.Modo is "simular" or "automatico" ? Cfg.Modo : "desligado";
            Cfg.Espera = Math.Clamp(Cfg.Espera, 1, 30); Cfg.Voltar = Math.Clamp(Cfg.Voltar, 1, 30);
            Cfg.Cena2 ??= ""; Cfg.Momentos2 ??= new List<string>();
            try { File.WriteAllText(arquivo, JsonSerializer.Serialize(Cfg, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception e) { Registro.Erro("gravar musicos.json", e); }
            AjustarOuvinte(); Zerar();
        }
        // fora do ar ninguém lê o som: com o automático ligado, a "bomba" do Som lê a mistura para o detector ouvir
        void AjustarOuvinte()
        {
            bool quer = Cfg.Modo != "desligado";
            if (quer != ouvindo) { som.Ouvinte(quer); ouvindo = quer; }
        }
        public void Pausar(bool sim) { Pausado = sim; if (sim) { nosso = false; } Registro.Info("🎶 músicos no canto: " + (sim ? "pausado no Ao vivo" : "retomado")); }
        void Zerar() { nosso = false; esperaFala = false; Estado = ""; brutoAntes = ""; voltarPara = ""; mandei = ""; }

        // chamado pela linha do som a cada bloco de 10 ms (estéreo intercalado, 48 kHz): só soma; nada pesado aqui
        public void Ouvir(float[] s, int n)
        {
            if (Cfg.Modo == "desligado") return;
            for (int i = 0; i + 1 < n; i += 2) { double m = (s[i] + s[i + 1]) * 0.5; acum += m * m; acumN++; }
            if (acumN < Bloco) return;
            var db = (float)(10 * Math.Log10(acum / acumN + 1e-12)); acum = 0; acumN = 0;
            lock (trava) { dbs[posDbs] = db; posDbs = (posDbs + 1) % Janela; if (nDbs < Janela) nDbs++; }
        }

        string PeloSom()
        {
            float[] v; lock (trava) { if (nDbs < Janela / 2) return ""; v = dbs.Take(nDbs).ToArray(); }
            var ord = v.OrderBy(x => x).ToArray();
            double forte = ord[(int)(ord.Length * 0.9)];
            if (forte < -50) { Pausas = double.NaN; return "silencio"; }
            double p = v.Count(x => x < forte - 15) / (double)v.Length; Pausas = p;
            return p <= 0.08 ? "canto" : p >= 0.18 ? "fala" : "";
        }

        string PelaMesa(DateTime agora)
        {
            if (!mesa.Conectada) return null;
            var vu = mesa.VuCanal; var vuPos = mesa.VuCanalPos; int nc = mesa.QuantosCanais;
            if (vu.Length < nc || vuPos.Length < nc || (agora - mesa.VuEm).TotalSeconds > 2) return null;
            double lim = som.Cfg.MisturaLimiarFala;
            bool canto = false, fala = false; int papeis = 0;
            for (int c = 1; c <= nc; c++)
            {
                var papel = PapelDo(c); if (papel is "voz" or "fala") papeis++;
                bool aberto = vu[c - 1] > lim && vuPos[c - 1] > lim - 20;   // com som e com o fader aberto
                if (!aberto) continue;
                if (papel == "voz") canto = true; else if (papel == "fala") fala = true;
            }
            if (papeis == 0) return null;   // mesa sem nomes de canal: usa o som
            return canto ? "canto" : fala ? "fala" : "silencio";
        }
        string PapelDo(int n)
        {
            var nome = (mesa.NomeCanal(n) ?? "").Trim();
            if (som.Cfg.PapelCanais != null && (som.Cfg.PapelCanais.TryGetValue(nome.ToUpperInvariant(), out var p) || som.Cfg.PapelCanais.TryGetValue("#" + n, out p))) return p;
            return AuxMistura.PapelPeloNome(nome);
        }

        /// <summary>A cada 0,5 s (linha da tela). Devolve a cena para pôr no ar, ou null.</summary>
        /// <param name="programa">a cena no ar agora</param>
        /// <param name="fonteDe">fonte de uma cena (null = cena não existe)</param>
        /// <param name="itemTelao">tipo do item no telão do MiguelAngelus (null = não está seguindo)</param>
        /// <param name="momento">(1.0.2) momento do canto no telão ("Entrada", "Santo"…; null = não sabe)</param>
        public string Tique(DateTime agora, string programa, Func<string, string> fonteDe, string itemTelao, string momento = null)
        {
            AjustarOuvinte();
            if (Cfg.Modo == "desligado") { Situacao = ""; return null; }
            if (string.IsNullOrEmpty(Cfg.Cena) || fonteDe(Cfg.Cena) == null) { Situacao = "escolha a cena dos Músicos"; return null; }
            // (1.0.2) 2º ângulo nos momentos em que o povo fica em pé
            bool doisAng = !string.IsNullOrEmpty(Cfg.Cena2) && fonteDe(Cfg.Cena2) != null;
            bool emPe = doisAng && itemTelao == "canto" && !string.IsNullOrEmpty(momento) &&
                (Cfg.Momentos2 ?? new List<string>()).Any(x => string.Equals(x.Trim(), momento.Trim(), StringComparison.OrdinalIgnoreCase));
            var cenaMus = emPe ? Cfg.Cena2 : Cfg.Cena;
            Angulo = emPe ? "2º ângulo" : "";
            bool ehMus(string id) => !string.IsNullOrEmpty(id) && (id == Cfg.Cena || (doisAng && id == Cfg.Cena2));

            // canto × fala
            var pm = PelaMesa(agora);
            string b; if (pm != null) { b = pm; Fonte = "mesa"; Pausas = double.NaN; } else { b = PeloSom(); Fonte = "som"; }
            if (b != brutoAntes) { brutoAntes = b; brutoDesde = agora; }
            Bruto = b;
            double dur = (agora - brutoDesde).TotalSeconds;
            if (b == "canto" && dur >= Cfg.Espera) Estado = "canto";
            if (b == "fala" && dur >= Cfg.Voltar) { Estado = "fala"; esperaFala = false; }
            bool telaoOk = !Cfg.PeloRoteiro || itemTelao == null || itemTelao == "canto";

            // alguém trocou a cena à mão (ou o roteiro): respeita e espera a próxima fala
            bool acabeiDeMandar = (agora - mandeiEm).TotalSeconds < 3;
            bool simular = Cfg.Modo == "simular";
            bool noMus = simular ? nosso : ehMus(programa);   // no "só mostrar" a cena não muda de verdade
            var atualMus = simular ? (nosso ? mandei : "") : programa;   // qual das cenas dos Músicos está (ou estaria) no ar
            if (!simular && nosso && programa != mandei && !acabeiDeMandar)
            {
                nosso = false; esperaFala = true;
                Acao("troca à mão: o automático espera a próxima fala para voltar a agir");
            }

            string ir = null;
            if (Pausado) { Situacao = Texto("⏸ pausado", telaoOk); return null; }
            var fontePg = fonteDe(programa ?? "") ?? "";
            if (!nosso && Estado == "canto" && telaoOk && !esperaFala && !noMus && !fontePg.StartsWith("capa:") && !string.IsNullOrEmpty(programa))
            {
                voltarPara = programa; ir = cenaMus;
                Acao("canto: vai para a cena dos Músicos" + (emPe ? $" (2º ângulo: {momento}, povo em pé)" : ""));
            }
            else if (nosso && noMus && Estado == "canto" && telaoOk && atualMus != cenaMus)
            {
                // (1.0.2) continua o canto, mas o momento mudou (ex.: do Ofertório para o Santo): troca de ângulo
                ir = cenaMus;
                Acao(emPe ? $"{momento}: povo em pé, vai para o 2º ângulo dos Músicos" : "o povo sentou: volta para a cena dos Músicos de sempre");
            }
            else if (nosso && noMus && (Estado == "fala" || !telaoOk))
            {
                ir = !string.IsNullOrEmpty(voltarPara) && fonteDe(voltarPara) != null ? voltarPara : null;
                Acao(Estado == "fala" ? "fala: volta para a cena de antes" : "o telão saiu do canto: volta para a cena de antes");
                if (ir == null) nosso = false;
            }
            if (ir != null && simular) { nosso = ir == cenaMus; mandei = nosso ? ir : ""; UltimaAcao = "(faria) " + UltimaAcao; ir = null; }
            else if (ir != null) { nosso = ir == cenaMus; mandei = ir; mandeiEm = agora; }
            Situacao = Texto("", telaoOk);
            return ir;
        }

        string Texto(string pre, bool telaoOk)
        {
            var est = Bruto switch { "canto" => "🎶 canto", "fala" => "🗣 fala", "silencio" => "silêncio", _ => "…" };
            var de = Fonte == "mesa" ? "pela mesa" : double.IsNaN(Pausas) ? "pelo som" : $"pelo som, {Pausas:P0} de pausas";
            return string.Join(" · ", new[] { pre, $"{est} ({de})", telaoOk ? "" : "telão fora do canto", esperaFala ? "esperando a próxima fala (troca à mão)" : "", nosso ? (mandei == Cfg.Cena2 && !string.IsNullOrEmpty(Cfg.Cena2) ? "nos Músicos (2º ângulo)" : "nos Músicos") : "" }.Where(x => x != ""));
        }
        void Acao(string t) { UltimaAcao = $"{DateTime.Now:HH:mm:ss} {t}"; Registro.Info("🎶 músicos no canto (" + Cfg.Modo + "): " + t); }
    }
}
