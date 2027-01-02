'use strict';
/*
 * (1.0.1) 🎶 Músicos no canto: caixa no Roteiro (modo, cena, tempos) e aviso com ⏸ no Ao vivo.
 * Quem decide e troca a cena é o programa (Motor\Musicos.cs). Usa do app.js: $, E, esc, enviar.
 */
const MU = { est: null, mexendo: 0 };

function muOpcoes(sel, vazio) {
  const cenas = (E.cenas || []).filter(c => !(c.fonte || '').startsWith('capa:'));
  return `<option value="">${vazio}</option>` + cenas.map(c => `<option value="${esc(c.id)}" ${c.id === sel ? 'selected' : ''}>${esc(c.nome)}</option>`).join('') +
    (sel && !cenas.some(c => c.id === sel) ? `<option value="${esc(sel)}" selected>(cena apagada)</option>` : '');
}
function muCenas() {
  const h1 = muOpcoes(MU.est?.cena || '', '— escolha a cena —');
  if ($('#muCena').innerHTML !== h1) $('#muCena').innerHTML = h1;
  // (1.0.2) 2º ângulo
  const h2 = muOpcoes(MU.est?.cena2 || '', '— não usar —');
  if ($('#muCena2').innerHTML !== h2) $('#muCena2').innerHTML = h2;
}
// (1.0.2) momentos em que o povo fica em pé: usam o 2º ângulo
function muMomentos() {
  const m = MU.est, el = $('#muMomentos2');
  el.hidden = !m?.cena2;
  if (el.hidden) return;
  const marc = new Set(m.momentos2 || []);
  const html = '<span style="width:100%">Usar o 2º ângulo no canto de:</span>' + (m.momentosTodos || []).map(x =>
    `<label class="ck2"><input type="checkbox" data-mu2="${esc(x)}" ${marc.has(x) ? 'checked' : ''}> ${esc(x)}</label>`).join('');
  if (el.innerHTML !== html) el.innerHTML = html;
}
function muRender() {
  const m = MU.est; if (!m) return;
  if (Date.now() - MU.mexendo > 800 && !document.activeElement?.closest('#muBox')) {
    $('#muModo').value = m.modo; $('#muEspera').value = String(m.espera); $('#muVoltar').value = String(m.voltar); $('#muRoteiro').checked = !!m.peloRoteiro;
    muCenas(); muMomentos();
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
  const cena2 = $('#muCena2').value;
  if (cena2 && cena2 === $('#muCena').value) { alert('O 2º ângulo precisa ser outra cena (não a mesma dos Músicos).'); $('#muCena2').value = MU.est?.cena2 || ''; return; }
  const momentos2 = [...document.querySelectorAll('#muMomentos2 [data-mu2]')].filter(x => x.checked).map(x => x.dataset.mu2);
  const msg = { tipo: 'musicosCfg', modo: $('#muModo').value, cena: $('#muCena').value, espera: +$('#muEspera').value, voltar: +$('#muVoltar').value, peloRoteiro: $('#muRoteiro').checked, cena2 };
  if (!$('#muMomentos2').hidden) msg.momentos2 = momentos2;   // escondido: mantém os que estavam
  enviar(msg);
}
$('#muMomentos2').onchange = e => { if (e.target.dataset?.mu2) muEnviar(); };
$('#muModo').onchange = () => {
  if ($('#muModo').value === 'automatico' && !confirm('No automático o Cast troca a cena sozinho em todo canto (e volta na fala). Dá para pausar no Ao vivo. Ligar?')) { muRender(); return; }
  muEnviar();
};
$('#muCena').onchange = $('#muCena2').onchange = $('#muEspera').onchange = $('#muVoltar').onchange = $('#muRoteiro').onchange = muEnviar;
$('#muVivoPausa').onclick = () => enviar({ tipo: 'musicosPausar', on: !MU.est?.pausado });

window.chrome?.webview?.addEventListener('message', e => {
  const t = e.data?.tipo;
  if (t === 'musicos') { MU.est = e.data; muRender(); }
  if (t === 'estado' && MU.est) setTimeout(muCenas, 0);
});
enviar({ tipo: 'musicosPedir' });
