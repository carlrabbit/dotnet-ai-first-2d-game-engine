using System.Text.Json;

namespace M069.Scratchpad.Sp2;

/// <summary>The scratchpad replay, extended: two synchronized runs, strategy colours, selection and overlays.</summary>
internal static class Viewer
{
    public static void Write(string path, List<object> traces) =>
        Write(path, [.. traces.Select(t => JsonSerializer.Serialize(t, Study.Json))], "M069-SP2 local navigation replays");

    public static void Write(string path, List<string> traces, string title)
    {
        var parts = Page.Replace("__TITLE__", title, StringComparison.Ordinal).Split("__DATA__");
        using var file = new StreamWriter(path);
        file.Write(parts[0]);
        file.Write('[');
        for (var i = 0; i < traces.Count; i++)
        {
            file.Write(i == 0 ? "" : ",\n");
            file.Write(traces[i]);
        }

        file.Write(']');
        file.Write(parts[1]);
    }

    private const string Page = """
        <!doctype html>
        <meta charset="utf-8">
        <title>__TITLE__</title>
        <style>
          body{font:14px system-ui;margin:16px;background:#fff;color:#111}
          .pane{display:inline-block;vertical-align:top;width:calc(50% - 8px);min-width:420px}
          canvas{border:1px solid #888;width:100%;display:block;margin:6px 0;cursor:pointer}
          select,button,input{font:inherit} input[type=range]{width:420px;vertical-align:middle}
          .key span{display:inline-block;margin-right:12px} .key i{display:inline-block;width:10px;height:10px;border-radius:5px;margin-right:4px}
          pre{margin:4px 0;white-space:pre-wrap;font-size:12px;min-height:3em}
        </style>
        <h1>__TITLE__</h1>
        <p>REAL engine: F1 MovementService with the experimental locomotion seam. Nothing here is a detached simulation.
           Click an actor to inspect it in both panes.</p>
        <div>
          Scenario <select id="scenario"></select>
          <button id="play">Play</button> <input id="t" type="range" min="0" value="0" step="0.033"> <span id="clock"></span>
          speed <select id="rate"><option>0.25</option><option>0.5</option><option selected>1</option><option>2</option><option>4</option></select>
        </div>
        <div>
          <label><input type="checkbox" id="trail" checked> trails</label>
          <label><input type="checkbox" id="want" checked> wanted velocity (dashed)</label>
          <label><input type="checkbox" id="got" checked> accepted velocity</label>
          <label><input type="checkbox" id="local" checked> detour waypoints</label>
          <label><input type="checkbox" id="goal"> goals</label>
          <label><input type="checkbox" id="guide"> route target and look ahead (dotted)</label>
          <label><input type="checkbox" id="leader" checked> leader link</label>
          <label><input type="checkbox" id="intent" checked> held intention</label>
        </div>
        <div class="key" id="key"></div>
        <div id="panes"></div>
        <script>
        const traces = __DATA__;
        const palette = {'A':'#1f6fd1','B1':'#d9710c','B2':'#8a4fbf','B2-side-cont-noretreat':'#c2378f','C':'#178a43',
          'L1':'#b8960b','L2':'#0e8f99','H-B1+L1':'#c43232','H-C+L2':'#6b6b00',
          'P':'#d9710c','D':'#8a4fbf','D-resp':'#c2378f','W':'#b8960b','F':'#7a4a22','C+I300':'#5aa02c','P+I300':'#e0457b',
          'L2+':'#005f73','H-P+L2+':'#c43232','H-W+L2+':'#444bb0','Holder':'#888','Standing':'#888','Passive':'#555'};
        const $ = id => document.getElementById(id);
        const names = [...new Set(traces.map(t => t.header.name))];
        names.forEach(n => $('scenario').add(new Option(n, n)));
        let time = 0, playing = false, selected = -1, last = 0;
        const panes = [0, 1].map(side => {
          const div = document.createElement('div'); div.className = 'pane';
          const run = document.createElement('select'), c = document.createElement('canvas'), info = document.createElement('pre');
          div.append(run, c, info); $('panes').append(div);
          const pane = {run, c, info, trace: null};
          run.onchange = () => { pane.trace = traces[+run.value]; draw(); };
          c.onclick = e => {
            const r = c.getBoundingClientRect(), s = c.width / pane.trace.width;
            const x = (e.clientX - r.left) * c.width / r.width / s, z = (e.clientY - r.top) * c.width / r.width / s;
            const f = frameOf(pane);
            selected = pane.trace.actors.findIndex((a, i) => Math.hypot(f[i][0] - x, f[i][1] - z) <= a.radius);
            draw();
          };
          return pane;
        });
        function frameOf(p) { return p.trace.frames[Math.min(p.trace.frames.length - 1, Math.floor(time / p.trace.dt + 1e-6))]; }
        function duration() { return Math.max(...panes.map(p => (p.trace.frames.length - 1) * p.trace.dt)); }
        function load() {
          const name = $('scenario').value, options = traces.map((t, i) => [t, i]).filter(([t]) => t.header.name === name);
          panes.forEach((p, side) => {
            p.run.replaceChildren(...options.map(([t, i]) => new Option(`${t.header.config} · ${t.header.hz} Hz · ${t.header.set}`, i)));
            const pick = options[Math.min(side === 0 ? 0 : options.length - 1, options.length - 1)];
            p.run.value = pick[1]; p.trace = pick[0];
          });
          time = 0; selected = -1; $('t').max = duration(); draw();
        }
        function arrow(g, x, z, vx, vz, s, colour, dash) {
          if (!vx && !vz) return;
          g.strokeStyle = colour; g.setLineDash(dash); g.beginPath(); g.moveTo(x * s, z * s);
          g.lineTo((x + vx * 0.4) * s, (z + vz * 0.4) * s); g.stroke(); g.setLineDash([]);
        }
        function draw() {
          const used = new Set();
          panes.forEach(p => {
            const t = p.trace, c = p.c, g = c.getContext('2d');
            // One viewport for both: the scenario's own rectangle.
            c.width = 900; c.height = Math.round(900 * t.height / t.width);
            const s = c.width / t.width, frame = frameOf(p), index = t.frames.indexOf(frame);
            g.clearRect(0, 0, c.width, c.height);
            g.fillStyle = '#000';
            for (const [x0, z0, x1, z1] of t.walls) g.fillRect(x0 * s, z0 * s, (x1 - x0) * s, (z1 - z0) * s);
            t.actors.forEach((a, i) => {
              const [x, z, status, wx, wz, vx, vz, note, local] = frame[i], colour = palette[a.policy] || '#444';
              used.add(a.policy);
              if (x === 0 && z === 0) return;
              if ($('trail').checked) {
                g.strokeStyle = colour + '88'; g.lineWidth = 1; g.beginPath();
                for (let k = Math.max(0, index - Math.round(3 / t.dt)); k <= index; k++) g.lineTo(t.frames[k][i][0] * s, t.frames[k][i][1] * s);
                g.stroke();
              }
              g.lineWidth = i === selected ? 4 : 1.5; g.strokeStyle = i === selected ? '#000' : colour;
              g.fillStyle = colour + (status.startsWith('Ar') ? '30' : '77');
              g.beginPath();
              if (a.kind === 'Passive') g.rect((x - 20) * s, (z - 20) * s, 40 * s, 40 * s); else g.arc(x * s, z * s, a.radius * s, 0, 7);
              g.fill(); g.stroke(); g.lineWidth = 2;
              if (status.startsWith('Bl')) { g.strokeStyle = '#d00'; g.beginPath(); g.arc(x * s, z * s, (a.radius + 6) * s, 0, 7); g.stroke(); }
              if ($('want').checked) arrow(g, x, z, wx, wz, s, '#000', [4, 3]);
              if ($('got').checked) arrow(g, x, z, vx, vz, s, colour, []);
              if ($('local').checked && local.length) {
                g.strokeStyle = colour; g.setLineDash([2, 3]); g.beginPath(); g.moveTo(x * s, z * s);
                for (let k = 0; k < local.length; k += 2) { g.lineTo(local[k] * s, local[k + 1] * s); }
                g.stroke(); g.setLineDash([]);
                for (let k = 0; k < local.length; k += 2) g.strokeRect(local[k] * s - 3, local[k + 1] * s - 3, 6, 6);
              }
              const guide = frame[i][9] || [], leader = frame[i][10] ?? -1, intent = frame[i][11] || '';
              if (guide.length && ($('guide').checked || i === selected)) {
                g.strokeStyle = colour; g.setLineDash([1, 5]); g.beginPath(); g.moveTo(x * s, z * s);
                for (let k = 0; k < guide.length; k += 2) g.lineTo(guide[k] * s, guide[k + 1] * s);
                g.stroke(); g.setLineDash([]); g.strokeRect(guide[0] * s - 2, guide[1] * s - 2, 4, 4);
              }
              if ($('leader').checked && leader >= 0) {
                g.strokeStyle = '#000'; g.lineWidth = 1; g.beginPath(); g.moveTo(x * s, z * s);
                g.lineTo(frame[leader][0] * s, frame[leader][1] * s); g.stroke(); g.lineWidth = 2;
              }
              if ($('intent').checked && intent) { g.fillStyle = '#111'; g.fillText(intent, x * s - 14, (z - a.radius) * s - 3); }
              if (a.kind === 'Mover' && ($('goal').checked || i === selected)) {
                const [gx, gz] = a.goal; g.strokeStyle = colour; g.beginPath();
                g.moveTo(gx * s - 6, gz * s - 6); g.lineTo(gx * s + 6, gz * s + 6); g.moveTo(gx * s + 6, gz * s - 6); g.lineTo(gx * s - 6, gz * s + 6); g.stroke();
              }
              g.fillStyle = '#111'; g.fillText(i, x * s - 4, z * s + 3);
            });
            if (selected >= 0 && selected < t.actors.length) {
              const a = t.actors[selected], [x, z, status, wx, wz, vx, vz, note] = frame[selected];
              p.info.textContent = `actor ${selected} ${a.policy} radius ${a.radius} hard ${a.hard} soft ${a.soft} ${a.cohort}\n` +
                `at ${x},${z} → goal ${a.goal} ${status}\nwanted ${wx},${wz} accepted ${vx},${vz} cm/s ${note}\n` +
                `target ${(frame[selected][9] || []).slice(0, 2)} leader ${frame[selected][10] ?? -1} ${frame[selected][11] || ''}`;
            } else {
              const movers = t.actors.filter(a => a.kind === 'Mover').length;
              const arrived = frame.filter((f, i) => t.actors[i].kind === 'Mover' && f[2].startsWith('Ar')).length;
              p.info.textContent = `arrived ${arrived}/${movers}`;
            }
          });
          $('key').replaceChildren(...[...used].map(u => {
            const span = document.createElement('span'), dot = document.createElement('i');
            dot.style.background = palette[u] || '#444'; span.append(dot, u); return span;
          }));
          $('t').value = time; $('clock').textContent = time.toFixed(2) + ' s';
        }
        $('scenario').onchange = load;
        $('play').onclick = () => { playing = !playing; $('play').textContent = playing ? 'Pause' : 'Play'; };
        $('t').oninput = () => { playing = false; $('play').textContent = 'Play'; time = +$('t').value; draw(); };
        ['trail', 'want', 'got', 'local', 'goal', 'guide', 'leader', 'intent'].forEach(id => $(id).onchange = draw);
        function tick(now) {
          if (playing) { time += Math.min(0.1, (now - last) / 1000) * +$('rate').value; if (time > duration()) time = 0; draw(); }
          last = now; requestAnimationFrame(tick);
        }
        load(); requestAnimationFrame(tick);
        </script>
        """;
}
