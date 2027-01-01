'use strict';
/*
 * (1.0.1) 🎶 Músicos no canto: caixa no Roteiro (modo, cena, tempos) e aviso com ⏸ no Ao vivo.
 * Quem decide e troca a cena é o programa (Motor\Musicos.cs). Usa do app.js: $, E, esc, enviar.
 */
const MU = { est: null, mexendo: 0 };

function muCenas() {
  const sel = MU.est?.cena || '';
  const cenas = (E.cenas || []).filter(c => !(c.fonte || '').startsWith('capa:'));
  const html = '<option value="">— escolha a cena —</option>' + cenas.map(c => `<option value="${esc(c.id)}" ${c.id === sel ? 'selected' : ''}>${esc(c.nome)}</option>`).join('') +
    (sel && !cenas.some(c => c.id === sel) ? `<option value="${esc(sel)}" selected>(cena apagada)</option>` : '');
  if ($('#muCena').innerHTML !== html) $('#muCena').innerHTML = html;
}
function muRender() {
  const m = MU.est; if (!m) return;
  if (Date.now() - MU.mexendo > 800 && !document.activeElement?.closest('#muBox')) {
    $('#muModo').value = m.modo; $('#muEspera').value = String(m.espera); $('#muVoltar').value = String(m.voltar); $('#muRoteiro').checked = !!m.peloRoteiro;
    muCenas();
  }
  $('#muSit').textContent = m.modo === 'desligado' ? '' : (m.situacao || '');
  $('#muUltima').textContent = m.modo === 'desligado' ? '' : (m.ultima ? 'Última: ' + m.ultima : '');
  // Ao vivo: só com o automático (ou o "só mostrar") ligado
  $('#muVivo').hidden = m.modo === 'desligado';
  $('#muVivo').classList.toggle('pausado', !!m.pausado);
  $('#muVivoTxt').textContent = '🎶 Músicos ' + (m.modo === 'simular' ? '(só mostrando)' : 'automático') + ': ' + (m.situacao || '…');
  $('#muVivoPausa').textContent = m.pausado ? '▶ Retomar' : '⏸ Pausar';
}
function muEnviar() {
  MU.mexendo = Date.now();
  if ($('#muModo').value === 'automatico' && !$('#muCena').value) alert('Escolha a cena dos Músicos.');
  enviar({ tipo: 'musicosCfg', modo: $('#muModo').value, cena: $('#muCena').value, espera: +$('#muEspera').value, voltar: +$('#muVoltar').value, peloRoteiro: $('#muRoteiro').checked });
}
$('#muModo').onchange = () => {
  if ($('#muModo').value === 'automatico' && !confirm('No automático o Cast troca a cena sozinho em todo canto (e volta na fala). Dá para pausar no Ao vivo. Ligar?')) { muRender(); return; }
  muEnviar();
};
$('#muCena').onchange = $('#muEspera').onchange = $('#muVoltar').onchange = $('#muRoteiro').onchange = muEnviar;
$('#muVivoPausa').onclick = () => enviar({ tipo: 'musicosPausar', on: !MU.est?.pausado });

window.chrome?.webview?.addEventListener('message', e => {
  const t = e.data?.tipo;
  if (t === 'musicos') { MU.est = e.data; muRender(); }
  if (t === 'estado' && MU.est) setTimeout(muCenas, 0);
});
enviar({ tipo: 'musicosPedir' });
