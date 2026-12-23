// (0.1.40) 🎛 Modo OBS (Ajustes › Transmissão): o Cast comanda o OBS pelo obs-websocket. Também a opção da Saída NDI
// com o som da mesa (backlog 30: Meet/Teams pelo NDI Webcam).
const OB = { ligado: false, botoes: false, conectado: false, transmitindo: false, gravando: false, cenasObs: [], mapa: {} };
const obsManda = () => OB.ligado && OB.botoes;

function renderObs(m) {
  Object.assign(OB, m);
  const foco = document.activeElement;
  $('#obsLigado').checked = !!m.ligado;
  if (foco !== $('#obsEnd')) $('#obsEnd').value = m.endereco || '127.0.0.1';
  if (foco !== $('#obsPorta')) $('#obsPorta').value = m.porta || 4455;
  $('#obsSenha').placeholder = m.temSenha ? 'guardada (digite outra para trocar)' : 'sem senha';
  $('#obsApagarSenha').hidden = !m.temSenha;
  $('#obsSeguir').checked = m.seguirCenas !== false;
  $('#obsBotoes').checked = !!m.botoes;
  const cor = m.conectado ? 'var(--ok)' : m.ligado ? 'var(--vivo)' : 'var(--su)';
  $('#obsEstado').innerHTML = !m.ligado ? 'Desligado.' :
    `<span class="dot" style="display:inline-block;width:8px;height:8px;border-radius:50%;background:${cor};margin-right:6px"></span>${esc(m.estado || '')}` +
    (m.conectado ? ` · cena no OBS: <b>${esc(m.cenaAtual || '—')}</b>${m.transmitindo ? ' · <b style="color:var(--vivo)">● transmitindo</b>' : ''}${m.gravando ? ' · <b style="color:var(--vivo)">⏺ gravando</b>' : ''}` : '');
  renderObsMapa();
  renderObsBotoes();
}

// cada cena do Cast e a cena do OBS que ela chama
function renderObsMapa() {
  const box = $('#obsMapa'); if (!box || box.contains(document.activeElement)) return;
  const cenas = (E.cenas || []);
  if (!cenas.length) { box.innerHTML = '<p class="dica">Sem cenas no Cast.</p>'; return; }
  const norm = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[^a-z0-9 ]/g, '').trim();
  box.innerHTML = cenas.map(c => {
    const esc1 = OB.mapa?.[c.id] || '';
    const auto = OB.cenasObs.find(o => norm(o) === norm(c.nome));
    const ops = [`<option value="">${auto ? 'mesmo nome: ' + esc(auto) : '— nenhuma de mesmo nome —'}</option>`, `<option value="-">não troca a cena do OBS</option>`]
      .concat(OB.cenasObs.map(o => `<option value="${esc(o)}">${esc(o)}</option>`));
    if (esc1 && esc1 !== '-' && !OB.cenasObs.includes(esc1)) ops.push(`<option value="${esc(esc1)}">${esc(esc1)} (não está no OBS agora)</option>`);
    return `<span>${esc(c.nome)}</span><select data-obs-cena="${esc(c.id)}">${ops.join('')}</select>`;
  }).join('');
  box.querySelectorAll('select').forEach(s => { s.value = OB.mapa?.[s.dataset.obsCena] || ''; });
}
$('#obsMapa').addEventListener('change', e => {
  const s = e.target.closest('[data-obs-cena]'); if (!s) return;
  enviar({ tipo: 'obsMapa', cena: s.dataset.obsCena, obs: s.value });
});

// com "os botões comandam o OBS", os botões de transmitir/gravar mostram o estado do OBS
function renderObsBotoes() {
  if (!obsManda()) return;
  const ar = $('#btnAr'), gr = $('#btnGravar'), gt = $('#btnGravarTopo');
  ar.classList.toggle('on', OB.transmitindo); ar.textContent = OB.transmitindo ? 'Encerrar transmissão do OBS' : 'Iniciar transmissão no OBS';
  gr.classList.toggle('on', OB.gravando); gr.textContent = OB.gravando ? '■ Parar gravação do OBS' : '● Gravar no OBS';
  gt.classList.toggle('on', OB.gravando); gt.textContent = OB.gravando ? '■ OBS gravando · Parar' : '● Gravar no OBS';
  const p = $('#pillSaida'); p.classList.toggle('vivo', OB.transmitindo); p.lastElementChild.textContent = OB.transmitindo ? 'AO VIVO (OBS)' : 'Fora do ar (OBS)';
  if (!OB.conectado) $('#saidaInfo').textContent = '🎛 Modo OBS: ' + (OB.estado || 'sem conexão');
  else $('#saidaInfo').textContent = '🎛 Modo OBS · cena ' + (OB.cenaAtual || '—');
}
{
  const ar0 = $('#btnAr').onclick, gr0 = $('#btnGravar').onclick;
  $('#btnAr').onclick = () => {
    if (!obsManda()) return ar0();
    if (!OB.conectado) return $('#avisoSaida').textContent = 'O OBS não está conectado (Ajustes › Transmissão › Modo OBS).';
    if (OB.transmitindo) { if (confirm('ENCERRAR a transmissão do OBS?')) enviar({ tipo: 'transmitir', ligar: false }); return; }
    if (confirm('Iniciar a transmissão no OBS (com os destinos configurados nele)?')) enviar({ tipo: 'transmitir', ligar: true });
  };
  $('#btnGravar').onclick = $('#btnGravarTopo').onclick = () => {
    if (!obsManda()) return gr0();
    if (!OB.conectado) return $('#avisoSaida').textContent = 'O OBS não está conectado (Ajustes › Transmissão › Modo OBS).';
    if (OB.gravando && !confirm('Parar a gravação do OBS?')) return;
    enviar({ tipo: 'gravar', ligar: !OB.gravando });
  };
}

$('#obsLigado').onchange = e => enviar({ tipo: 'obsCfg', ligado: e.target.checked });
$('#obsSeguir').onchange = e => enviar({ tipo: 'obsCfg', seguirCenas: e.target.checked });
$('#obsBotoes').onchange = e => {
  if (e.target.checked && !confirm('Com isto, os botões Iniciar transmissão e Gravar do Cast passam a ligar/desligar os do OBS, e o Cast não transmite nem grava sozinho por esses botões. Continuar?')) { e.target.checked = false; return; }
  enviar({ tipo: 'obsCfg', botoes: e.target.checked });
};
$('#obsSalvar').onclick = () => {
  enviar({ tipo: 'obsCfg', endereco: $('#obsEnd').value.trim(), porta: +$('#obsPorta').value || 4455, senha: $('#obsSenha').value, ligado: true });
  $('#obsSenha').value = '';
};
$('#obsApagarSenha').onclick = () => { if (confirm('Apagar a senha do OBS guardada neste computador?')) enviar({ tipo: 'obsCfg', apagarSenha: true }); };
$('#ajNdiComMesa').onchange = e => enviar({ tipo: 'ndiComMesa', on: e.target.checked });

if (NO_APP) {
  window.chrome.webview.addEventListener('message', e => {
    const m = e.data;
    if (m.tipo === 'obs') renderObs(m);
    else if (m.tipo === 'transmissao') renderObsBotoes();   // depois do renderSaida do app.js
    else if (m.tipo === 'saidaCfg') $('#ajNdiComMesa').checked = !!m.ndiComMesa;
    else if (m.tipo === 'estado') renderObsMapa();
  });
  enviar({ tipo: 'obsEstado' });
}
