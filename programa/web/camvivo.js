'use strict';
/*
 * (1.0.1) Câmera no Ao vivo, embaixo do Preview (pedido da Missa de 27/12/2026: o zoom e as setas ficavam só em
 * Ajustes › Câmeras, e a câmera era operada às cegas).
 *  - Automática: mexe na câmera da cena que está no Preview (a escolhida no ✎ da cena ou a da imagem NDI/USB) —
 *    o jeito certo é enquadrar no Preview e depois cortar.
 *  - Dá para escolher outra câmera na lista; se for a que está no Programa (no ar), o aviso fica vermelho.
 *  - Os comandos são os mesmos de Ajustes › Câmeras (ptzMover/ptzZoom/ptzParar/ptzHome, do app.js).
 * Usa do app.js: CAM, E, $, esc, enviar, ptzMover, ptzZoom, ptzParar, ptzHome, specCam; do camcena.js: ccSugerida.
 */
const CV = { escolhida: '', pvAntes: null, mov: '', aberto: localStorage.getItem('cast.camVivo') === '1' };
const cvCams = () => CAM.lista.filter(c => c.Ip);
const cvCena = id => E.cenas?.find(c => c.id === id);
const cvCamDaCena = id => { const c = cvCena(id); return c ? ccSugerida(c) : ''; };
const cvAlvo = () => CAM.lista.find(x => x.Id === (CV.escolhida || cvCamDaCena(E.preview)));

function cvRender() {
  const cams = cvCams();
  $('#cvBarra').hidden = !cams.length;
  if (!cams.length) return;
  // trocou a cena do Preview: volta para a automática
  if (CV.pvAntes !== E.preview) { CV.pvAntes = E.preview; CV.escolhida = ''; }
  $('#cvAbrir').classList.toggle('ativo', CV.aberto);
  $('#cvCorpo').hidden = !CV.aberto;
  if (!CV.aberto) return;
  const auto = cvCamDaCena(E.preview), nomeAuto = CAM.lista.find(x => x.Id === auto)?.Nome;
  const html = `<option value="">${nomeAuto ? 'Do Preview: ' + esc(nomeAuto) : 'Do Preview (a cena não tem câmera)'}</option>` +
    cams.map(x => `<option value="${esc(x.Id)}" ${x.Id === CV.escolhida ? 'selected' : ''}>${esc(x.Nome)}</option>`).join('');
  if ($('#cvCam').innerHTML !== html && document.activeElement !== $('#cvCam')) $('#cvCam').innerHTML = html;
  const alvo = cvAlvo(), noAr = alvo && alvo.Id === cvCamDaCena(E.programa);
  $('#cvCorpo').classList.toggle('sem', !alvo);
  $('#cvCorpo').classList.toggle('no-ar', !!noAr);
  $('#cvAviso').textContent = !alvo ? 'escolha a câmera' : noAr ? '● no ar: o movimento aparece na live' : '';
}

$('#cvAbrir').onclick = () => { CV.aberto = !CV.aberto; localStorage.setItem('cast.camVivo', CV.aberto ? '1' : '0'); if (!CAM.lista.length) enviar({ tipo: 'camPedir' }); cvRender(); };
$('#cvCam').onchange = () => { CV.escolhida = $('#cvCam').value; cvRender(); };
$('#cvCorpo').addEventListener('pointerdown', e => {
  const cam = cvAlvo(), m = e.target.closest('[data-cvmov]'), z = e.target.closest('[data-cvzoom]');
  if (!cam || (!m && !z)) return;
  const vel = +$('#cvVel').value;
  if (m?.dataset.cvmov === 'home') { ptzHome(cam); return; }
  e.preventDefault(); e.target.setPointerCapture?.(e.pointerId);
  if (m) { const [dx, dy] = m.dataset.cvmov.split(',').map(Number); ptzMover(cam, dx, dy, vel); CV.mov = 'mov'; }
  if (z) { ptzZoom(cam, +z.dataset.cvzoom, Math.round(vel * 7)); CV.mov = 'zoom'; }
});
const cvParar = () => { const cam = cvAlvo(); if (!cam || !CV.mov) { CV.mov = ''; return; } if (CV.mov === 'zoom') ptzZoom(cam, 0); else ptzParar(cam); CV.mov = ''; };
addEventListener('pointerup', cvParar); addEventListener('pointercancel', cvParar); addEventListener('blur', cvParar);

// redesenha quando chega o estado (cenas, Preview/Programa) ou a lista de câmeras
window.chrome?.webview?.addEventListener('message', e => {
  const t = e.data?.tipo;
  if (t === 'estado' || t === 'cameras' || t === 'cenas') setTimeout(cvRender, 0);
});
setInterval(() => { if (CV.pvAntes !== E.preview) cvRender(); }, 300);
if (!CAM.lista.length) enviar({ tipo: 'camPedir' });
cvRender();
