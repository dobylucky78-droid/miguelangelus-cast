// (17/12/2026) A volta do login do Google no navegador (http://127.0.0.1:<porta>/), igual em todos os programas da série.
// Antes o programa esperava só 5 minutos e só a 1ª conexão: se a pessoa demorasse (escolher conta, senha, confirmar no
// celular) ou o navegador abrisse antes uma conexão à toa (favicon, conexão adiantada), o "Continuar" do Google caía em
// "127.0.0.1 se recusou a se conectar" (aconteceu no treinamento de 17/12). Agora espera até 15 minutos, ignora o que
// não for a volta deste login e responde às páginas de logins antigos explicando o que fazer.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MiguelAngelusCast
{
    sealed class RetornoGoogle
    {
        public string Codigo, Erro;
        public static readonly TimeSpan Limite = TimeSpan.FromMinutes(15);
        public const string AvisoTempo = "o login no navegador passou de 15 minutos sem terminar — clique em conectar de novo e termine no mesmo computador";

        public static string Pagina(string titulo, string texto) =>
            "<h2 style='font-family:Segoe UI'>" + titulo + "</h2><p style='font-family:Segoe UI'>" + texto + "</p>";

        // devolve null quando acaba o tempo; o cancelamento (um clique novo em Conectar) vira OperationCanceledException
        public static async Task<RetornoGoogle> Esperar(TcpListener ouvinte, string estado, string htmlOk, CancellationToken cancelar = default)
        {
            var fim = DateTime.UtcNow + Limite;
            while (true)
            {
                var falta = fim - DateTime.UtcNow;
                if (falta <= TimeSpan.Zero) return null;
                var aceitar = ouvinte.AcceptTcpClientAsync();
                if (await Task.WhenAny(aceitar, Task.Delay(falta, cancelar)) != aceitar)
                {
                    cancelar.ThrowIfCancellationRequested();
                    return null;
                }
                using (var cli = aceitar.Result)
                {
                    var r = await Atender(cli, estado, htmlOk);
                    if (r != null) return r;
                }
            }
        }

        static async Task<RetornoGoogle> Atender(TcpClient cli, string estado, string htmlOk)
        {
            NetworkStream fluxo; string linha;
            try
            {
                fluxo = cli.GetStream();
                var buf = new byte[8192];
                var ler = fluxo.ReadAsync(buf, 0, buf.Length);
                if (await Task.WhenAny(ler, Task.Delay(10000)) != ler) return null;   // conexão aberta à toa
                var n = ler.Result; if (n <= 0) return null;
                linha = Encoding.ASCII.GetString(buf, 0, n).Split('\n')[0];          // GET /?state=..&code=.. HTTP/1.1
            }
            catch { return null; }
            var consulta = linha.Split(' ').ElementAtOrDefault(1) ?? "";
            var q = new Dictionary<string, string>();
            if (consulta.Contains("?"))
                foreach (var p in consulta.Substring(consulta.IndexOf('?') + 1).Split('&'))
                {
                    var kv = p.Split('=');
                    if (!q.ContainsKey(kv[0])) q[kv[0]] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
                }
            if (!q.TryGetValue("state", out var est)) { await Responder(fluxo, 404, ""); return null; }   // favicon e afins
            if (est != estado)
            {
                await Responder(fluxo, 200, Pagina("Esta p&aacute;gina &eacute; de um login antigo.", "Volte ao programa e clique em conectar de novo."));
                return null;
            }
            q.TryGetValue("code", out var codigo); q.TryGetValue("error", out var erro);
            if (string.IsNullOrEmpty(codigo)) { codigo = null; if (string.IsNullOrEmpty(erro)) erro = "resposta inválida"; }
            await Responder(fluxo, 200, codigo != null ? htmlOk : Pagina("N&atilde;o foi poss&iacute;vel conectar.", WebUtility.HtmlEncode(erro)));
            return new RetornoGoogle { Codigo = codigo, Erro = erro };
        }

        static async Task Responder(NetworkStream fluxo, int status, string html)
        {
            try
            {
                var corpo = Encoding.UTF8.GetBytes(html);
                var cab = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {corpo.Length}\r\nConnection: close\r\n\r\n");
                await fluxo.WriteAsync(cab, 0, cab.Length); await fluxo.WriteAsync(corpo, 0, corpo.Length);
            }
            catch { }
        }
    }
}