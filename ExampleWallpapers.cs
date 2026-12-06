using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

/// <summary>
/// Installiert standardmäßige, sofort lauffähige Beispiel-Wallpaper in die FancyEngine-Bibliothek:
/// 1) Dino Jump (interaktives Desktop-Game per Klick/Leertaste/Pfeiltasten)
/// 2) Cyber Monolith 3D (echte WebGL2-3D-Szene mit Licht, Kamera-Parallax &amp; Audio-Reaktion)
/// 3) Aurora Fluid Lab (interaktiver WebGL2-GPU-Shader mit Cursor-Wellen &amp; Nordlichtern)
/// </summary>
public static class ExampleWallpapers
{
    const string SeedMarker = ".examples-v1";
    static bool _checkedThisSession;

    public static void EnsureSeeded(bool force = false)
    {
        if (_checkedThisSession && !force) return;
        _checkedThisSession = true;
        try
        {
            Directory.CreateDirectory(Config.WallpaperDir);
            var marker = Path.Combine(Config.WallpaperDir, SeedMarker);
            if (!force && File.Exists(marker)) return;

            SeedDinoJump(force);
            SeedCyberMonolith3D(force);
            SeedAuroraShader(force);

            File.WriteAllText(marker, "v1");
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void WriteExample(string folderName, string sourceId, string title, string projectJson, string indexHtml, Action<Graphics, int, int> drawPreview, bool force)
    {
        var dir = Path.Combine(Config.WallpaperDir, folderName);
        var manifestPath = Path.Combine(dir, SceneWallpaper.ManifestFileName);
        if (!force && File.Exists(manifestPath)) return;

        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "project.json"), projectJson, Encoding.UTF8);
        File.WriteAllText(Path.Combine(dir, "index.html"), indexHtml, Encoding.UTF8);

        var previewPath = Path.Combine(dir, "preview.png");
        try
        {
            using var bmp = new Bitmap(480, 270, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                drawPreview(g, 480, 270);
            }
            bmp.Save(previewPath, ImageFormat.Png);
        }
        catch { }

        var manifest = new WebWallpaperManifest
        {
            Type = "web",
            Title = title,
            Entry = "index.html",
            Preview = File.Exists(previewPath) ? "preview.png" : null,
            SourceId = sourceId,
            ConverterVersion = SceneWallpaper.CurrentConverterVersion
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
    }

    static void SeedDinoJump(bool force)
    {
        const string projectJson = """
        {
          "title": "Dino Jump (Desktop-Game)",
          "type": "web",
          "file": "index.html",
          "preview": "preview.png",
          "general": {
            "supportsaudioprocessing": true,
            "properties": {
              "theme": {
                "text": "Farbschema",
                "type": "combo",
                "value": "neon",
                "options": [
                  { "label": "Neon Cyber", "value": "neon" },
                  { "label": "Sakura Sunset", "value": "sakura" },
                  { "label": "Retro Classic", "value": "retro" }
                ]
              },
              "speed": { "text": "Geschwindigkeit", "type": "slider", "value": 1.0, "min": 0.6, "max": 2.0, "step": 0.1 },
              "autoplay": { "text": "Auto-Demo im Leerlauf", "type": "bool", "value": true },
              "stars": { "text": "Sternenhimmel & Berge", "type": "bool", "value": true },
              "accentcolor": { "text": "Akzentfarbe", "type": "color", "value": "0.22 0.78 0.96" }
            }
          }
        }
        """;

        const string html = """
        <!DOCTYPE html>
        <html lang="de">
        <head>
        <meta charset="utf-8"/>
        <title>Dino Jump (Desktop-Game)</title>
        <style>
          * { margin: 0; padding: 0; box-sizing: border-box; }
          html, body { width: 100%; height: 100%; overflow: hidden; background: #0a0c18; font-family: 'Segoe UI', system-ui, sans-serif; user-select: none; }
          canvas { position: fixed; inset: 0; width: 100%; height: 100%; display: block; }
        </style>
        </head>
        <body>
        <canvas id="c"></canvas>
        <script>
        (() => {
          const canvas = document.getElementById('c');
          const ctx = canvas.getContext('2d');
          let W = 1920, H = 1080, dpr = 1;
          function resize() {
            dpr = Math.min(window.devicePixelRatio || 1, 2);
            W = window.innerWidth || 1920;
            H = window.innerHeight || 1080;
            canvas.width = Math.round(W * dpr);
            canvas.height = Math.round(H * dpr);
          }
          window.addEventListener('resize', resize);
          resize();

          const cfg = { theme: 'neon', speed: 1.0, autoplay: true, stars: true, accent: '#38c6f4' };
          function parseWeColor(v) {
            if (!v) return null;
            if (typeof v === 'string' && v.startsWith('#')) return v;
            const p = String(v).trim().split(/\s+/).map(Number);
            if (p.length >= 3 && p.every(Number.isFinite)) {
              const s = (p[0] > 1 || p[1] > 1 || p[2] > 1) ? 1 : 255;
              return `rgb(${Math.round(p[0]*s)},${Math.round(p[1]*s)},${Math.round(p[2]*s)})`;
            }
            return null;
          }
          window.wallpaperPropertyListener = {
            applyUserProperties(props) {
              if (!props) return;
              if (props.theme) cfg.theme = String(props.theme.value ?? cfg.theme);
              if (props.speed) cfg.speed = Math.max(0.5, Math.min(2.5, Number(props.speed.value) || 1));
              if (props.autoplay) cfg.autoplay = !!props.autoplay.value;
              if (props.stars) cfg.stars = !!props.stars.value;
              if (props.accentcolor) { const c = parseWeColor(props.accentcolor.value); if (c) cfg.accent = c; }
            }
          };

          let audioBass = 0;
          if (window.wallpaperRegisterAudioListener) {
            window.wallpaperRegisterAudioListener(arr => {
              if (!arr || arr.length < 8) return;
              let s = 0; for (let i = 0; i < 8; i++) s += arr[i] || 0;
              audioBass = audioBass * 0.75 + Math.min(1, s / 4) * 0.25;
            });
          }

          let actx = null;
          function beep(freq, dur, type = 'square') {
            if (window.__feMuted) return;
            try {
              actx ??= new (window.AudioContext || window.webkitAudioContext)();
              if (actx.state === 'suspended') actx.resume();
              const o = actx.createOscillator(), g = actx.createGain();
              o.type = type; o.frequency.value = freq;
              const vol = Math.max(0.01, Math.min(0.18, (window.__feVolume ?? 0.5) * 0.14));
              g.gain.setValueAtTime(vol, actx.currentTime);
              g.gain.exponentialRampToValueAtTime(0.0001, actx.currentTime + dur);
              o.connect(g); g.connect(actx.destination);
              o.start(); o.stop(actx.currentTime + dur);
            } catch {}
          }

          const themes = {
            neon:   { sky0: '#070a18', sky1: '#161136', sun: '#ff2e93', ground: '#1a1f3d', line: '#38c6f4', dino: '#38c6f4', obs: '#ff3b7f', txt: '#e9f4ff' },
            sakura: { sky0: '#160d24', sky1: '#3a1c3d', sun: '#ff96b4', ground: '#24152c', line: '#ff7eb3', dino: '#ffd1e3', obs: '#ff5c8a', txt: '#fff0f6' },
            retro:  { sky0: '#141619', sky1: '#23262c', sun: '#e0e0e0', ground: '#1b1d22', line: '#c8cdd6', dino: '#f0f4f8', obs: '#a0aab8', txt: '#f0f4f8' }
          };

          const stars = Array.from({ length: 90 }, () => ({ x: Math.random(), y: Math.random() * 0.62, r: 0.8 + Math.random() * 1.8, ph: Math.random() * 6.28 }));
          const dino = { y: 0, vy: 0, jumps: 0, duck: false, legT: 0 };
          let obstacles = [], dust = [], score = 0, hiScore = 0, speed = 460, gameOver = false, manualUntil = 0;
          try { hiScore = Number(localStorage.getItem('fe_dino_hi') || 0) || 0; } catch {}

          function spawnDust(x, y, n) {
            for (let i = 0; i < n; i++) dust.push({ x, y, vx: -80 - Math.random() * 140, vy: -30 - Math.random() * 90, life: 0.4 + Math.random() * 0.3, age: 0, r: 2 + Math.random() * 3 });
          }

          function resetGame(isManual) {
            obstacles = []; dust = []; score = 0; speed = 460; gameOver = false;
            dino.y = 0; dino.vy = 0; dino.jumps = 0; dino.duck = false;
            if (isManual) manualUntil = performance.now() + 20000;
          }

          function doJump(isManual) {
            if (isManual) manualUntil = performance.now() + 20000;
            if (gameOver) { resetGame(isManual); return; }
            if (dino.jumps < 2) {
              dino.vy = dino.jumps === 0 ? 780 : 650;
              dino.jumps++;
              dino.duck = false;
              spawnDust(W * 0.16, groundY() - dino.y, 7);
              beep(dino.jumps === 1 ? 520 : 690, 0.08, 'triangle');
            }
          }

          window.addEventListener('mousedown', e => {
            if (e.button === 2) { dino.duck = true; manualUntil = performance.now() + 20000; }
            else doJump(true);
          });
          window.addEventListener('mouseup', e => { if (e.button === 2) dino.duck = false; });
          window.addEventListener('keydown', e => {
            if (e.code === 'Space' || e.code === 'ArrowUp' || e.code === 'KeyW') doJump(true);
            else if (e.code === 'ArrowDown' || e.code === 'KeyS') { dino.duck = true; manualUntil = performance.now() + 20000; if (dino.y > 0) dino.vy = Math.min(dino.vy, -650); }
            else if (e.code === 'KeyR' || e.code === 'Enter') resetGame(true);
          });
          window.addEventListener('keyup', e => {
            if (e.code === 'ArrowDown' || e.code === 'KeyS') dino.duck = false;
          });

          const groundY = () => H * 0.76;
          let spawnTimer = 1.1, lastTs = performance.now(), groundOff = 0;

          function drawDino(x, y, duck, col) {
            const s = Math.max(0.85, Math.min(1.4, H / 900));
            ctx.save();
            ctx.translate(x, y);
            ctx.scale(s, s);
            ctx.fillStyle = col;
            ctx.shadowColor = col;
            ctx.shadowBlur = 14;
            if (duck) {
              ctx.fillRect(-26, -28, 56, 20);
              ctx.fillRect(22, -32, 22, 16);
              ctx.fillStyle = '#070a18'; ctx.fillRect(34, -29, 4, 4);
              ctx.fillStyle = col;
              const l = Math.sin(dino.legT * 18) > 0;
              ctx.fillRect(-10, -8, 8, l ? 8 : 5);
              ctx.fillRect(8, -8, 8, l ? 5 : 8);
            } else {
              // Tail + Body + Head
              ctx.fillRect(-26, -34, 14, 10);
              ctx.fillRect(-16, -42, 30, 26);
              ctx.fillRect(4, -62, 24, 22);
              ctx.fillRect(24, -56, 8, 10);
              ctx.fillRect(14, -34, 10, 5); // arm
              // Eye
              ctx.fillStyle = '#070a18'; ctx.fillRect(16, -57, 4, 4);
              // Legs
              ctx.fillStyle = col;
              const l = dino.y > 2 ? 0 : Math.sin(dino.legT * 18);
              ctx.fillRect(-10, -16, 8, l >= 0 ? 16 : 11);
              ctx.fillRect(4, -16, 8, l < 0 ? 16 : 11);
            }
            ctx.restore();
          }

          function frame(ts) {
            const dt = Math.min(0.05, Math.max(0.001, (ts - lastTs) / 1000));
            lastTs = ts;
            const t = ts * 0.001;
            const th = themes[cfg.theme] || themes.neon;
            const accent = cfg.theme === 'neon' ? cfg.accent : th.line;
            const gy = groundY();
            const dinoX = W * 0.16;
            const isAuto = cfg.autoplay && ts > manualUntil;

            if (!gameOver) {
              const effSpd = speed * cfg.speed;
              speed = Math.min(920, speed + dt * 9);
              score += dt * 14 * cfg.speed;
              if (score > hiScore) { hiScore = score; try { localStorage.setItem('fe_dino_hi', String(Math.floor(hiScore))); } catch {} }
              groundOff = (groundOff + effSpd * dt) % 64;
              dino.legT += dt * (effSpd / 460);

              // Auto-play AI when idle
              if (isAuto && obstacles.length > 0) {
                const next = obstacles.find(o => o.x + o.w > dinoX - 10);
                if (next) {
                  const dist = next.x - dinoX;
                  if (next.kind === 'bird' && next.y < gy - 42 && dist < 170 && dist > -10) dino.duck = true;
                  else {
                    dino.duck = false;
                    if (dist < effSpd * 0.34 && dist > 20 && dino.y <= 1) doJump(false);
                  }
                } else dino.duck = false;
              }

              // Physics
              const grav = 2250;
              dino.vy -= grav * dt;
              dino.y += dino.vy * dt;
              if (dino.y <= 0) {
                if (dino.jumps > 0) spawnDust(dinoX, gy, 5);
                dino.y = 0; dino.vy = 0; dino.jumps = 0;
              }

              // Obstacles
              spawnTimer -= dt * cfg.speed;
              if (spawnTimer <= 0) {
                const bird = score > 120 && Math.random() < 0.28;
                if (bird) {
                  obstacles.push({ kind: 'bird', x: W + 60, y: gy - (Math.random() < 0.5 ? 58 : 105), w: 46, h: 28, ph: Math.random() * 6 });
                } else {
                  const cnt = Math.random() < 0.35 ? 2 : 1;
                  const h = 44 + Math.random() * 26;
                  obstacles.push({ kind: 'cactus', x: W + 60, y: gy - h, w: cnt * 24 + 10, h, cnt });
                }
                spawnTimer = Math.max(0.65, 1.55 - (speed - 460) * 0.0011) + Math.random() * 0.65;
              }

              const dW = dino.duck ? 50 : 32, dH = dino.duck ? 28 : 54;
              const dBox = { l: dinoX - 14, r: dinoX + dW - 14, t: gy - dino.y - dH, b: gy - dino.y - 4 };

              for (let i = obstacles.length - 1; i >= 0; i--) {
                const o = obstacles[i];
                o.x -= effSpd * dt * (o.kind === 'bird' ? 1.12 : 1.0);
                if (o.x + o.w < -80) { obstacles.splice(i, 1); continue; }
                if (dBox.r > o.x + 5 && dBox.l < o.x + o.w - 5 && dBox.b > o.y + 5 && dBox.t < o.y + o.h - 5) {
                  gameOver = true;
                  beep(160, 0.22, 'sawtooth');
                  spawnDust(dinoX, gy - dino.y - 20, 18);
                  if (isAuto) setTimeout(() => { if (gameOver) resetGame(false); }, 1200);
                }
              }
            }

            for (let i = dust.length - 1; i >= 0; i--) {
              const p = dust[i]; p.age += dt;
              if (p.age >= p.life) { dust.splice(i, 1); continue; }
              p.x += p.vx * dt; p.y += p.vy * dt; p.vy += 260 * dt;
            }

            // Render
            ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
            const grad = ctx.createLinearGradient(0, 0, 0, H);
            grad.addColorStop(0, th.sky0); grad.addColorStop(0.75, th.sky1); grad.addColorStop(1, th.ground);
            ctx.fillStyle = grad; ctx.fillRect(0, 0, W, H);

            if (cfg.stars) {
              for (const s of stars) {
                ctx.globalAlpha = 0.35 + 0.55 * Math.sin(t * 2.1 + s.ph);
                ctx.fillStyle = '#ffffff';
                ctx.beginPath(); ctx.arc(s.x * W, s.y * H, s.r, 0, Math.PI * 2); ctx.fill();
              }
              ctx.globalAlpha = 1;
              // Glowing retro sun with audio pulse
              const sunR = Math.min(W, H) * (0.11 + audioBass * 0.025);
              const sg = ctx.createRadialGradient(W * 0.72, gy - sunR * 1.1, sunR * 0.1, W * 0.72, gy - sunR * 1.1, sunR * 2.1);
              sg.addColorStop(0, th.sun); sg.addColorStop(0.5, th.sun + '55'); sg.addColorStop(1, 'transparent');
              ctx.fillStyle = sg; ctx.beginPath(); ctx.arc(W * 0.72, gy - sunR * 1.1, sunR * 2.1, 0, Math.PI * 2); ctx.fill();
              // Parallax mountains
              ctx.fillStyle = th.ground;
              ctx.beginPath(); ctx.moveTo(0, gy);
              for (let x = 0; x <= W + 80; x += 80) {
                const mh = 50 + Math.sin(x * 0.005 + t * 0.15) * 35 + Math.cos(x * 0.011) * 25;
                ctx.lineTo(x, gy - mh);
              }
              ctx.lineTo(W, gy); ctx.closePath(); ctx.fill();
            }

            // Ground + neon grid lines
            ctx.fillStyle = th.ground; ctx.fillRect(0, gy, W, H - gy);
            ctx.strokeStyle = accent; ctx.lineWidth = 2.5;
            ctx.shadowColor = accent; ctx.shadowBlur = 12;
            ctx.beginPath(); ctx.moveTo(0, gy); ctx.lineTo(W, gy); ctx.stroke();
            ctx.shadowBlur = 0;
            ctx.strokeStyle = accent + '44'; ctx.lineWidth = 1;
            for (let x = -groundOff; x < W; x += 64) {
              ctx.beginPath(); ctx.moveTo(x, gy); ctx.lineTo(x - 140, H); ctx.stroke();
            }

            // Obstacles
            for (const o of obstacles) {
              ctx.save();
              ctx.fillStyle = th.obs; ctx.shadowColor = th.obs; ctx.shadowBlur = 12;
              if (o.kind === 'bird') {
                const flap = Math.sin(t * 14 + o.ph) * 10;
                ctx.fillRect(o.x, o.y + 8, 36, 12);
                ctx.fillRect(o.x - 10, o.y + 10, 12, 6);
                ctx.beginPath(); ctx.moveTo(o.x + 12, o.y + 10); ctx.lineTo(o.x + 28, o.y + 10 + flap); ctx.lineTo(o.x + 28, o.y + 16); ctx.fill();
              } else {
                for (let k = 0; k < o.cnt; k++) {
                  const cx = o.x + k * 24 + 8;
                  ctx.fillRect(cx, o.y, 12, o.h);
                  ctx.fillRect(cx - 8, o.y + 14, 8, 6); ctx.fillRect(cx - 8, o.y + 6, 4, 12);
                  ctx.fillRect(cx + 12, o.y + 20, 8, 6); ctx.fillRect(cx + 16, o.y + 10, 4, 14);
                }
              }
              ctx.restore();
            }

            // Dust
            for (const p of dust) {
              ctx.globalAlpha = Math.max(0, 1 - p.age / p.life);
              ctx.fillStyle = accent;
              ctx.beginPath(); ctx.arc(p.x, p.y, p.r, 0, Math.PI * 2); ctx.fill();
            }
            ctx.globalAlpha = 1;

            drawDino(dinoX, gy - dino.y, dino.duck, cfg.theme === 'neon' ? cfg.accent : th.dino);

            // Subtle HUD bottom-left
            ctx.fillStyle = th.txt; ctx.globalAlpha = 0.85;
            ctx.font = '700 22px "Segoe UI", monospace';
            ctx.textAlign = 'left';
            ctx.fillText(`SCORE ${String(Math.floor(score)).padStart(5, '0')}   HI ${String(Math.floor(hiScore)).padStart(5, '0')}`, 42, gy + 44);
            ctx.font = '500 13px "Segoe UI", sans-serif'; ctx.globalAlpha = 0.55;
            ctx.fillText(gameOver ? 'GAME OVER — Klick oder Leertaste zum Neustart' : (isAuto ? 'AUTO-DEMO · Klick oder Leertaste zum Mitspielen (Doppelsprung!)' : 'Klick / Leertaste = Sprung · Rechtsklick / ↓ = Ducken'), 42, gy + 70);
            ctx.globalAlpha = 1;

            requestAnimationFrame(frame);
          }
          requestAnimationFrame(frame);
        })();
        </script>
        </body>
        </html>
        """;

        WriteExample("Example - Dino Jump (Game)", "fe-example-dino-jump", "Dino Jump (Desktop-Game)", projectJson, html, (g, w, h) =>
        {
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(10, 12, 28), Color.FromArgb(30, 18, 62), 90f);
            g.FillRectangle(bg, 0, 0, w, h);
            using var sunBr = new SolidBrush(Color.FromArgb(200, 255, 46, 147));
            g.FillEllipse(sunBr, 310, 50, 96, 96);
            using var gnd = new SolidBrush(Color.FromArgb(24, 28, 56));
            g.FillRectangle(gnd, 0, 198, w, h - 198);
            using var linePen = new Pen(Color.FromArgb(56, 198, 244), 3);
            g.DrawLine(linePen, 0, 198, w, 198);
            using var dinoBr = new SolidBrush(Color.FromArgb(56, 198, 244));
            g.FillRectangle(dinoBr, 90, 142, 34, 34);
            g.FillRectangle(dinoBr, 112, 122, 24, 24);
            g.FillRectangle(dinoBr, 96, 176, 9, 20);
            g.FillRectangle(dinoBr, 114, 176, 9, 14);
            using var obsBr = new SolidBrush(Color.FromArgb(255, 59, 127));
            g.FillRectangle(obsBr, 290, 150, 16, 48);
            g.FillRectangle(obsBr, 280, 164, 10, 8);
            g.FillRectangle(obsBr, 306, 168, 10, 8);
            using var f = new Font("Segoe UI", 16, FontStyle.Bold);
            g.DrawString("DINO JUMP · GAME", f, Brushes.White, 22, 20);
        }, force);
    }

    static void SeedCyberMonolith3D(bool force)
    {
        const string projectJson = """
        {
          "title": "Cyber Monolith 3D",
          "type": "web",
          "file": "index.html",
          "preview": "preview.png",
          "general": {
            "supportsaudioprocessing": true,
            "properties": {
              "primarycolor": { "text": "Hauptfarbe", "type": "color", "value": "0.22 0.78 0.96" },
              "accentcolor": { "text": "Lichtfarbe", "type": "color", "value": "0.75 0.35 0.95" },
              "orbitspeed": { "text": "Kamera-Tempo", "type": "slider", "value": 1.0, "min": 0.0, "max": 3.0, "step": 0.1 },
              "audioreactive": { "text": "Audio-Reaktion", "type": "bool", "value": true },
              "showgrid": { "text": "3D-Bodenraster", "type": "bool", "value": true }
            }
          }
        }
        """;

        const string html = """
        <!DOCTYPE html>
        <html lang="de">
        <head>
        <meta charset="utf-8"/>
        <title>Cyber Monolith 3D</title>
        <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#060812}canvas{position:fixed;inset:0;width:100%;height:100%;display:block}</style>
        </head>
        <body>
        <canvas id="gl"></canvas>
        <script>
        (() => {
          const canvas = document.getElementById('gl');
          const gl = canvas.getContext('webgl2', { antialias: true, powerPreference: 'high-performance' });
          if (!gl) return;

          const cfg = { primary: [0.22, 0.78, 0.96], accent: [0.75, 0.35, 0.95], speed: 1.0, audio: true, grid: true };
          function parseRgb(v) {
            if (!v) return null;
            if (typeof v === 'string' && v.startsWith('#') && v.length >= 7)
              return [parseInt(v.slice(1,3),16)/255, parseInt(v.slice(3,5),16)/255, parseInt(v.slice(5,7),16)/255];
            const p = String(v).trim().split(/\s+/).map(Number);
            if (p.length >= 3 && p.every(Number.isFinite)) return p[0]>1||p[1]>1||p[2]>1 ? [p[0]/255,p[1]/255,p[2]/255] : [p[0],p[1],p[2]];
            return null;
          }
          window.wallpaperPropertyListener = {
            applyUserProperties(props) {
              if (!props) return;
              if (props.primarycolor) { const c = parseRgb(props.primarycolor.value); if (c) cfg.primary = c; }
              if (props.accentcolor) { const c = parseRgb(props.accentcolor.value); if (c) cfg.accent = c; }
              if (props.orbitspeed) cfg.speed = Math.max(0, Math.min(4, Number(props.orbitspeed.value) ?? 1));
              if (props.audioreactive) cfg.audio = !!props.audioreactive.value;
              if (props.showgrid) cfg.grid = !!props.showgrid.value;
            }
          };

          let audioBass = 0, pulseWave = 0, mx = 0.5, my = 0.5;
          if (window.wallpaperRegisterAudioListener) {
            window.wallpaperRegisterAudioListener(arr => {
              if (!arr || arr.length < 8) return;
              let s = 0; for (let i = 0; i < 8; i++) s += arr[i] || 0;
              audioBass = audioBass * 0.75 + Math.min(1, s / 4) * 0.25;
            });
          }
          window.addEventListener('mousemove', e => { mx = e.clientX / Math.max(1, innerWidth); my = e.clientY / Math.max(1, innerHeight); });
          window.addEventListener('click', () => { pulseWave = 1.0; });

          const vs = `#version 300 es
            in vec3 aPos; in vec3 aNrm;
            uniform mat4 uMvp; uniform mat4 uModel;
            out vec3 vNrm; out vec3 vWorld;
            void main() {
              vec4 w = uModel * vec4(aPos, 1.0);
              vWorld = w.xyz;
              vNrm = mat3(uModel) * aNrm;
              gl_Position = uMvp * w;
            }`;
          const fs = `#version 300 es
            precision highp float;
            in vec3 vNrm; in vec3 vWorld;
            uniform vec3 uEye, uPrimary, uAccent;
            uniform float uTime, uAudio, uPulse, uWire;
            out vec4 outColor;
            void main() {
              if (uWire > 0.5) {
                float fade = exp(-length(vWorld.xz) * 0.085);
                vec3 c = mix(uPrimary, uAccent, 0.5 + 0.5 * sin(vWorld.z * 0.4 - uTime * 2.0));
                outColor = vec4(c * (0.65 + uAudio * 0.8 + uPulse * 0.7), fade * 0.85);
                return;
              }
              vec3 N = normalize(vNrm);
              vec3 V = normalize(uEye - vWorld);
              vec3 L1 = normalize(vec3(3.5, 4.5, 3.0) - vWorld);
              vec3 L2 = normalize(vec3(-4.0, -1.5, -2.5) - vWorld);
              float d1 = max(dot(N, L1), 0.0), d2 = max(dot(N, L2), 0.0);
              float s1 = pow(max(dot(N, normalize(L1 + V)), 0.0), 48.0);
              float fres = pow(1.0 - max(dot(N, V), 0.0), 3.0);
              vec3 base = vec3(0.05, 0.07, 0.14);
              vec3 col = base + uPrimary * (d1 * 0.75 + s1 * 1.1) + uAccent * (d2 * 0.65 + fres * (0.9 + uAudio * 0.9 + uPulse));
              outColor = vec4(col, 1.0);
            }`;

          function makeProg() {
            const c = (t, s) => { const sh = gl.createShader(t); gl.shaderSource(sh, s); gl.compileShader(sh); return sh; };
            const p = gl.createProgram();
            gl.attachShader(p, c(gl.VERTEX_SHADER, vs));
            gl.attachShader(p, c(gl.FRAGMENT_SHADER, fs));
            gl.linkProgram(p);
            return p;
          }
          const prog = makeProg();
          const loc = k => gl.getUniformLocation(prog, k);

          // Build 3D Octahedron crystal mesh
          const octV = [
            0,1.6,0,  0,0,1,  1,0,0,   0,1.6,0,  1,0,0,  0,0,-1,
            0,1.6,0,  0,0,-1, -1,0,0,  0,1.6,0, -1,0,0,  0,0,1,
            0,-1.6,0, 1,0,0,  0,0,1,   0,-1.6,0, 0,0,-1, 1,0,0,
            0,-1.6,0,-1,0,0,  0,0,-1,  0,-1.6,0, 0,0,1, -1,0,0
          ];
          const octInter = [];
          for (let i = 0; i < octV.length; i += 9) {
            const a = octV.slice(i, i+3), b = octV.slice(i+3, i+6), c = octV.slice(i+6, i+9);
            const u = [b[0]-a[0], b[1]-a[1], b[2]-a[2]], v = [c[0]-a[0], c[1]-a[1], c[2]-a[2]];
            const n = [u[1]*v[2]-u[2]*v[1], u[2]*v[0]-u[0]*v[2], u[0]*v[1]-u[1]*v[0]];
            const l = Math.hypot(...n) || 1;
            const nn = [n[0]/l, n[1]/l, n[2]/l];
            octInter.push(...a, ...nn, ...b, ...nn, ...c, ...nn);
          }
          const octVao = gl.createVertexArray();
          gl.bindVertexArray(octVao);
          const ovb = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, ovb);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(octInter), gl.STATIC_DRAW);
          gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 24, 0);
          gl.enableVertexAttribArray(1); gl.vertexAttribPointer(1, 3, gl.FLOAT, false, 24, 12);

          // Build 3D floor grid + orbiting ring lines
          const gridPts = [];
          for (let i = -14; i <= 14; i++) {
            gridPts.push(i, -2.1, -14, 0,1,0,  i, -2.1, 14, 0,1,0);
            gridPts.push(-14, -2.1, i, 0,1,0,  14, -2.1, i, 0,1,0);
          }
          const gridVao = gl.createVertexArray();
          gl.bindVertexArray(gridVao);
          const gvb = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, gvb);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(gridPts), gl.STATIC_DRAW);
          gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 24, 0);
          gl.enableVertexAttribArray(1); gl.vertexAttribPointer(1, 3, gl.FLOAT, false, 24, 12);

          const ringPts = [];
          const segs = 96;
          for (let i = 0; i < segs; i++) {
            const a0 = (i / segs) * Math.PI * 2, a1 = ((i + 1) / segs) * Math.PI * 2;
            ringPts.push(Math.cos(a0)*2.4, 0, Math.sin(a0)*2.4, 0,1,0, Math.cos(a1)*2.4, 0, Math.sin(a1)*2.4, 0,1,0);
          }
          const ringVao = gl.createVertexArray();
          gl.bindVertexArray(ringVao);
          const rvb = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, rvb);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(ringPts), gl.STATIC_DRAW);
          gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 24, 0);
          gl.enableVertexAttribArray(1); gl.vertexAttribPointer(1, 3, gl.FLOAT, false, 24, 12);

          const mul = (a, b) => {
            const o = new Float32Array(16);
            for (let c=0;c<4;c++) for (let r=0;r<4;r++) o[c*4+r]=a[r]*b[c*4]+a[4+r]*b[c*4+1]+a[8+r]*b[c*4+2]+a[12+r]*b[c*4+3];
            return o;
          };
          const persp = (fov, asp, n, f) => {
            const t = 1 / Math.tan(fov * 0.5), nf = 1 / (n - f);
            return new Float32Array([t/asp,0,0,0, 0,t,0,0, 0,0,(f+n)*nf,-1, 0,0,2*f*n*nf,0]);
          };
          const lookAt = (e, c, u) => {
            const z = [e[0]-c[0], e[1]-c[1], e[2]-c[2]], zl = Math.hypot(...z)||1; z[0]/=zl; z[1]/=zl; z[2]/=zl;
            const x = [u[1]*z[2]-u[2]*z[1], u[2]*z[0]-u[0]*z[2], u[0]*z[1]-u[1]*z[0]], xl = Math.hypot(...x)||1; x[0]/=xl; x[1]/=xl; x[2]/=xl;
            const y = [z[1]*x[2]-z[2]*x[1], z[2]*x[0]-z[0]*x[2], z[0]*x[1]-z[1]*x[0]];
            return new Float32Array([x[0],y[0],z[0],0, x[1],y[1],z[1],0, x[2],y[2],z[2],0, -(x[0]*e[0]+x[1]*e[1]+x[2]*e[2]), -(y[0]*e[0]+y[1]*e[1]+y[2]*e[2]), -(z[0]*e[0]+z[1]*e[1]+z[2]*e[2]), 1]);
          };
          const trs = (tx, ty, tz, rx, ry, sc) => {
            const cx=Math.cos(rx), sx=Math.sin(rx), cy=Math.cos(ry), sy=Math.sin(ry);
            return new Float32Array([
              cy*sc, sx*sy*sc, -cx*sy*sc, 0,
              0, cx*sc, sx*sc, 0,
              sy*sc, -sx*cy*sc, cx*cy*sc, 0,
              tx, ty, tz, 1
            ]);
          };

          let last = performance.now(), smx = 0.5, smy = 0.5;
          function render(ts) {
            const dt = Math.min(0.05, (ts - last) / 1000); last = ts;
            const t = ts * 0.001;
            pulseWave = Math.max(0, pulseWave - dt * 1.8);
            smx += (mx - smx) * Math.min(1, dt * 6);
            smy += (my - smy) * Math.min(1, dt * 6);
            const w = Math.max(1, Math.round(innerWidth * Math.min(devicePixelRatio||1, 2)));
            const h = Math.max(1, Math.round(innerHeight * Math.min(devicePixelRatio||1, 2)));
            if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }

            gl.viewport(0, 0, w, h);
            gl.clearColor(0.025, 0.032, 0.075, 1);
            gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
            gl.enable(gl.DEPTH_TEST);
            gl.enable(gl.BLEND);
            gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
            gl.useProgram(prog);

            const ang = t * 0.25 * cfg.speed + (smx - 0.5) * 1.4;
            const eye = [Math.sin(ang) * 6.8, 1.4 + (0.5 - smy) * 2.2, Math.cos(ang) * 6.8];
            const vp = mul(persp(52 * Math.PI / 180, w / h, 0.1, 100), lookAt(eye, [0, 0, 0], [0, 1, 0]));
            const au = cfg.audio ? audioBass : 0;

            gl.uniformMatrix4fv(loc('uMvp'), false, vp);
            gl.uniform3fv(loc('uEye'), eye);
            gl.uniform3fv(loc('uPrimary'), cfg.primary);
            gl.uniform3fv(loc('uAccent'), cfg.accent);
            gl.uniform1f(loc('uTime'), t);
            gl.uniform1f(loc('uAudio'), au);
            gl.uniform1f(loc('uPulse'), pulseWave);

            if (cfg.grid) {
              gl.uniform1f(loc('uWire'), 1.0);
              gl.uniformMatrix4fv(loc('uModel'), false, new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,(t*1.5)%1,1]));
              gl.bindVertexArray(gridVao);
              gl.drawArrays(gl.LINES, 0, gridPts.length / 6);
            }

            // Orbiting neon rings
            gl.uniform1f(loc('uWire'), 1.0);
            gl.bindVertexArray(ringVao);
            gl.uniformMatrix4fv(loc('uModel'), false, trs(0, 0.15, 0, 0.55 + Math.sin(t*0.5)*0.2, t * 0.7, 1.0 + au * 0.22 + pulseWave * 0.35));
            gl.drawArrays(gl.LINES, 0, ringPts.length / 6);
            gl.uniformMatrix4fv(loc('uModel'), false, trs(0, 0.15, 0, -0.65, -t * 0.55, 1.25 + au * 0.18));
            gl.drawArrays(gl.LINES, 0, ringPts.length / 6);

            // Center + orbiting 3D crystals
            gl.uniform1f(loc('uWire'), 0.0);
            gl.bindVertexArray(octVao);
            gl.uniformMatrix4fv(loc('uModel'), false, trs(0, Math.sin(t * 1.4) * 0.25, 0, Math.sin(t*0.4)*0.15, t * 0.8, 1.0 + au * 0.28 + pulseWave * 0.2));
            gl.drawArrays(gl.TRIANGLES, 0, octInter.length / 6);
            for (let i = 0; i < 6; i++) {
              const a = t * 0.55 + (i / 6) * Math.PI * 2;
              const r = 3.1 + Math.sin(t + i) * 0.3;
              gl.uniformMatrix4fv(loc('uModel'), false, trs(Math.cos(a)*r, Math.sin(t*1.6+i)*0.55, Math.sin(a)*r, t + i, -t * 1.2, 0.26 + au * 0.12));
              gl.drawArrays(gl.TRIANGLES, 0, octInter.length / 6);
            }
            requestAnimationFrame(render);
          }
          requestAnimationFrame(render);
        })();
        </script>
        </body>
        </html>
        """;

        WriteExample("Example - Cyber Monolith 3D", "fe-example-cyber-3d", "Cyber Monolith 3D", projectJson, html, (g, w, h) =>
        {
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(8, 12, 30), Color.FromArgb(22, 12, 48), 90f);
            g.FillRectangle(bg, 0, 0, w, h);
            using var gridPen = new Pen(Color.FromArgb(90, 56, 198, 244), 1.5f);
            for (int x = 0; x <= w; x += 48) g.DrawLine(gridPen, w / 2, 165, x, h);
            for (int y = 180; y < h; y += 24) g.DrawLine(gridPen, 0, y, w, y);
            using var ringPen = new Pen(Color.FromArgb(200, 191, 90, 242), 2.5f);
            g.DrawEllipse(ringPen, 140, 82, 200, 74);
            var pts = new[] { new Point(240, 44), new Point(290, 124), new Point(240, 194), new Point(190, 124) };
            using var crys = new LinearGradientBrush(new Rectangle(190, 44, 100, 150), Color.FromArgb(56, 198, 244), Color.FromArgb(191, 90, 242), 45f);
            g.FillPolygon(crys, pts);
            using var f = new Font("Segoe UI", 16, FontStyle.Bold);
            g.DrawString("CYBER MONOLITH · 3D", f, Brushes.White, 22, 20);
        }, force);
    }

    static void SeedAuroraShader(bool force)
    {
        const string projectJson = """
        {
          "title": "Aurora Fluid Lab (GPU-Shader)",
          "type": "web",
          "file": "index.html",
          "preview": "preview.png",
          "general": {
            "supportsaudioprocessing": true,
            "properties": {
              "color1": { "text": "Nordlicht-Farbe 1", "type": "color", "value": "0.10 0.92 0.72" },
              "color2": { "text": "Nordlicht-Farbe 2", "type": "color", "value": "0.52 0.28 0.98" },
              "flowspeed": { "text": "Strömungstempo", "type": "slider", "value": 1.0, "min": 0.2, "max": 2.5, "step": 0.1 },
              "ripplestrength": { "text": "Maus-Wellenstärke", "type": "slider", "value": 1.0, "min": 0.0, "max": 2.0, "step": 0.1 },
              "audioreactive": { "text": "Audio-Reaktion", "type": "bool", "value": true }
            }
          }
        }
        """;

        const string html = """
        <!DOCTYPE html>
        <html lang="de">
        <head>
        <meta charset="utf-8"/>
        <title>Aurora Fluid Lab</title>
        <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#040711}canvas{position:fixed;inset:0;width:100%;height:100%;display:block}</style>
        </head>
        <body>
        <canvas id="gl"></canvas>
        <script>
        (() => {
          const canvas = document.getElementById('gl');
          const gl = canvas.getContext('webgl2', { antialias: false, powerPreference: 'high-performance' });
          if (!gl) return;
          const cfg = { c1: [0.10, 0.92, 0.72], c2: [0.52, 0.28, 0.98], speed: 1.0, ripple: 1.0, audio: true };
          function parseRgb(v) {
            if (!v) return null;
            if (typeof v === 'string' && v.startsWith('#') && v.length >= 7)
              return [parseInt(v.slice(1,3),16)/255, parseInt(v.slice(3,5),16)/255, parseInt(v.slice(5,7),16)/255];
            const p = String(v).trim().split(/\s+/).map(Number);
            if (p.length >= 3 && p.every(Number.isFinite)) return p[0]>1||p[1]>1||p[2]>1 ? [p[0]/255,p[1]/255,p[2]/255] : [p[0],p[1],p[2]];
            return null;
          }
          window.wallpaperPropertyListener = {
            applyUserProperties(props) {
              if (!props) return;
              if (props.color1) { const c = parseRgb(props.color1.value); if (c) cfg.c1 = c; }
              if (props.color2) { const c = parseRgb(props.color2.value); if (c) cfg.c2 = c; }
              if (props.flowspeed) cfg.speed = Math.max(0.1, Math.min(4, Number(props.flowspeed.value) || 1));
              if (props.ripplestrength) cfg.ripple = Math.max(0, Math.min(3, Number(props.ripplestrength.value) ?? 1));
              if (props.audioreactive) cfg.audio = !!props.audioreactive.value;
            }
          };

          let audioBass = 0, mx = 0.5, my = 0.5, clickPulse = 0, clickX = 0.5, clickY = 0.5;
          if (window.wallpaperRegisterAudioListener) {
            window.wallpaperRegisterAudioListener(arr => {
              if (!arr || arr.length < 8) return;
              let s = 0; for (let i = 0; i < 8; i++) s += arr[i] || 0;
              audioBass = audioBass * 0.75 + Math.min(1, s / 4) * 0.25;
            });
          }
          window.addEventListener('mousemove', e => { mx = e.clientX / Math.max(1, innerWidth); my = 1 - e.clientY / Math.max(1, innerHeight); });
          window.addEventListener('click', e => { clickX = e.clientX / Math.max(1, innerWidth); clickY = 1 - e.clientY / Math.max(1, innerHeight); clickPulse = 1.0; });

          const vs = `#version 300 es
            in vec2 aPos; out vec2 vUv;
            void main() { vUv = aPos * 0.5 + 0.5; gl_Position = vec4(aPos, 0.0, 1.0); }`;
          const fs = `#version 300 es
            precision highp float;
            in vec2 vUv;
            uniform vec2 uRes, uMouse, uClick;
            uniform float uTime, uAudio, uRipple, uClickPulse;
            uniform vec3 uC1, uC2;
            out vec4 outColor;
            float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
            float noise(vec2 p) {
              vec2 i = floor(p), f = fract(p); f = f*f*(3.0-2.0*f);
              return mix(mix(hash(i), hash(i+vec2(1,0)), f.x), mix(hash(i+vec2(0,1)), hash(i+vec2(1,1)), f.x), f.y);
            }
            float fbm(vec2 p) {
              float v = 0.0, a = 0.5;
              for (int i = 0; i < 5; i++) { v += a * noise(p); p = p * 2.04 + vec2(7.3, 13.1); a *= 0.5; }
              return v;
            }
            void main() {
              vec2 uv = vUv;
              vec2 asp = vec2(uRes.x / max(1.0, uRes.y), 1.0);
              vec2 md = (uv - uMouse) * asp;
              float mDist = length(md);
              uv += normalize(md + 0.0001) * sin(mDist * 26.0 - uTime * 4.5) * exp(-mDist * 5.0) * 0.015 * uRipple;
              vec2 cd = (uv - uClick) * asp;
              float cDist = length(cd);
              float ring = exp(-abs(cDist - (1.0 - uClickPulse) * 0.85) * 24.0) * uClickPulse;

              vec3 sky = mix(vec3(0.015, 0.025, 0.07), vec3(0.04, 0.03, 0.12), uv.y);
              float n1 = fbm(vec2(uv.x * 2.8 + uTime * 0.14, uv.y * 1.4 - uTime * 0.05));
              float n2 = fbm(vec2(uv.x * 4.2 - uTime * 0.18 + n1 * 1.2, uv.y * 2.1 + uTime * 0.06));
              float band = exp(-abs(uv.y - 0.55 - (n1 - 0.5) * 0.35) * 5.5) * (0.6 + n2 * 0.9);
              float band2 = exp(-abs(uv.y - 0.42 - (n2 - 0.5) * 0.3) * 6.5) * (0.5 + n1 * 0.8);
              vec3 aurora = uC1 * band * (1.05 + uAudio * 0.8) + uC2 * band2 * (0.95 + uAudio * 0.6);
              float starCell = hash(floor(vUv * vec2(260.0, 150.0)));
              float star = smoothstep(0.994, 0.999, starCell) * (0.5 + 0.5 * sin(uTime * 3.0 + starCell * 60.0));
              vec3 col = sky + aurora + vec3(star * 0.85) + mix(uC1, uC2, 0.5) * ring * 0.85;
              col += uC1 * exp(-mDist * 7.0) * 0.18 * uRipple;
              outColor = vec4(col, 1.0);
            }`;

          const c = (t, s) => { const sh = gl.createShader(t); gl.shaderSource(sh, s); gl.compileShader(sh); return sh; };
          const prog = gl.createProgram();
          gl.attachShader(prog, c(gl.VERTEX_SHADER, vs));
          gl.attachShader(prog, c(gl.FRAGMENT_SHADER, fs));
          gl.linkProgram(prog);
          const loc = k => gl.getUniformLocation(prog, k);
          const vb = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, vb);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
          gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

          let last = performance.now();
          function frame(ts) {
            const dt = Math.min(0.05, (ts - last) / 1000); last = ts;
            clickPulse = Math.max(0, clickPulse - dt * 1.1);
            const w = Math.max(1, Math.round(innerWidth * Math.min(devicePixelRatio||1, 1.5)));
            const h = Math.max(1, Math.round(innerHeight * Math.min(devicePixelRatio||1, 1.5)));
            if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
            gl.viewport(0, 0, w, h);
            gl.useProgram(prog);
            gl.uniform2f(loc('uRes'), w, h);
            gl.uniform2f(loc('uMouse'), mx, my);
            gl.uniform2f(loc('uClick'), clickX, clickY);
            gl.uniform1f(loc('uTime'), ts * 0.001 * cfg.speed);
            gl.uniform1f(loc('uAudio'), cfg.audio ? audioBass : 0);
            gl.uniform1f(loc('uRipple'), cfg.ripple);
            gl.uniform1f(loc('uClickPulse'), clickPulse);
            gl.uniform3fv(loc('uC1'), cfg.c1);
            gl.uniform3fv(loc('uC2'), cfg.c2);
            gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
            requestAnimationFrame(frame);
          }
          requestAnimationFrame(frame);
        })();
        </script>
        </body>
        </html>
        """;

        WriteExample("Example - Aurora Fluid Lab", "fe-example-aurora-shader", "Aurora Fluid Lab (GPU-Shader)", projectJson, html, (g, w, h) =>
        {
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(6, 12, 28), Color.FromArgb(20, 12, 46), 90f);
            g.FillRectangle(bg, 0, 0, w, h);
            using var p1 = new Pen(Color.FromArgb(180, 26, 235, 184), 28);
            using var p2 = new Pen(Color.FromArgb(140, 133, 72, 250), 22);
            g.DrawBezier(p1, -20, 160, 120, 60, 320, 210, 500, 90);
            g.DrawBezier(p2, -20, 200, 150, 110, 300, 240, 500, 140);
            using var f = new Font("Segoe UI", 16, FontStyle.Bold);
            g.DrawString("AURORA FLUID · SHADER", f, Brushes.White, 22, 20);
        }, force);
    }
}
