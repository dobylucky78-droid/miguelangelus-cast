// (0.1.33) 🖥 Janela de saída: o programa (o que está no ar) numa janela sem os controles do Cast, para apresentar no
// Google Meet / Zoom / Teams ("Apresentar › Uma janela") ou mandar para outro monitor. Duplo clique ou F11 = tela cheia;
// Esc sai da tela cheia. Mostra até 30 q/s, copiando o quadro que o motor já entrega para a gravação (Mesa.QuadroDeSaida).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MiguelAngelusCast.Motor
{
    public sealed class JanelaSaida : Form
    {
        public static JanelaSaida Aberta { get; private set; }
        readonly Mesa mesa;
        readonly object trava = new object();
        byte[] px = Array.Empty<byte>(); int l, a; bool novo;
        Bitmap bmp; readonly Timer relogio = new Timer { Interval = 33 };
        FormBorderStyle bordaAntes; FormWindowState estadoAntes; Rectangle limitesAntes; bool cheia;

        public static void Alternar(Mesa m, Form dono)
        {
            if (Aberta != null) { Aberta.Close(); return; }
            Aberta = new JanelaSaida(m); Aberta.Show();
        }

        JanelaSaida(Mesa m)
        {
            mesa = m;
            Text = "MiguelAngelus Cast — Saída";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = Color.Black; DoubleBuffered = true; KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1280, 720);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            mesa.QuadroDeSaida += Receber;
            relogio.Tick += (s, e) => { if (novo) Invalidate(); };
            relogio.Start();
            DoubleClick += (s, e) => TelaCheia(!cheia);
            KeyDown += (s, e) => { if (e.KeyCode == Keys.F11) TelaCheia(!cheia); else if (e.KeyCode == Keys.Escape && cheia) TelaCheia(false); };
            FormClosed += (s, e) => { mesa.QuadroDeSaida -= Receber; relogio.Dispose(); bmp?.Dispose(); Aberta = null; };
        }

        // linha do motor: só copia (rápido) e marca que tem quadro novo
        void Receber(Imagem q)
        {
            if (q == null || q.L <= 0 || q.Px.Length < q.L * q.A * 4) return;
            lock (trava)
            {
                if (px.Length != q.L * q.A * 4) px = new byte[q.L * q.A * 4];
                Buffer.BlockCopy(q.Px, 0, px, 0, px.Length);
                l = q.L; a = q.A; novo = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Color.Black);
            lock (trava)
            {
                if (l <= 0) return;
                if (bmp == null || bmp.Width != l || bmp.Height != a) { bmp?.Dispose(); bmp = new Bitmap(l, a, PixelFormat.Format32bppRgb); }
                if (novo)
                {
                    var d = bmp.LockBits(new Rectangle(0, 0, l, a), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try { for (int y = 0; y < a; y++) Marshal.Copy(px, y * l * 4, d.Scan0 + y * d.Stride, l * 4); }
                    finally { bmp.UnlockBits(d); }
                    novo = false;
                }
            }
            // cabe inteiro, sem distorcer (faixas pretas se a janela não for 16:9)
            var k = Math.Min(ClientSize.Width / (double)bmp.Width, ClientSize.Height / (double)bmp.Height);
            int w = (int)(bmp.Width * k), h = (int)(bmp.Height * k);
            g.InterpolationMode = k < 1 ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(bmp, new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h));
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        void TelaCheia(bool on)
        {
            if (on == cheia) return;
            if (on)
            {
                bordaAntes = FormBorderStyle; estadoAntes = WindowState; limitesAntes = Bounds;
                var tela = Screen.FromControl(this).Bounds;
                FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Normal; Bounds = tela;
            }
            else { FormBorderStyle = bordaAntes; Bounds = limitesAntes; WindowState = estadoAntes; }
            cheia = on;
        }
    }
}
