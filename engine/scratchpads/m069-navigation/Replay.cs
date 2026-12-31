using System.Text.Json;

namespace M069.Scratchpad;

/// <summary>One self contained page: pick a recorded run, play or scrub it. No dependencies.</summary>
internal static class Replay
{
    public static void Write(string path, List<Trace> traces)
    {
        var data = JsonSerializer.Serialize(traces, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        File.WriteAllText(path, Page.Replace("__DATA__", data, StringComparison.Ordinal));
    }

    private const string Page = """
        <!doctype html>
        <meta charset="utf-8">
        <title>M069 navigation scratchpad replays</title>
        <style>
          body{font:14px system-ui;margin:16px;background:#fff;color:#111}
          canvas{border:1px solid #888;max-width:100%;display:block;margin-top:8px}
          select,button,input{font:inherit} input[type=range]{width:420px;vertical-align:middle}
        </style>
        <h1>M069 navigation scratchpad replays</h1>
        <p>Detached simulation, not engine behaviour. Blue: direct (A). Orange: reactive (B). Grey: standing body.
           Black: wall. Line: last second of motion.</p>
        <select id="run"></select> <button id="play">Pause</button>
        <input id="t" type="range" min="0" value="0"> <span id="clock"></span>
        <canvas id="c" width="900" height="700"></canvas>
        <script>
        const traces = __DATA__;
        const run = document.getElementById('run'), slider = document.getElementById('t'), play = document.getElementById('play');
        const c = document.getElementById('c'), g = c.getContext('2d');
        let current, frame = 0, playing = true, last = 0;
        traces.forEach((t, i) => run.add(new Option(t.name + ' — ' + t.note, i)));
        function load(i) { current = traces[i]; frame = 0; slider.max = current.frames.length - 1; draw(); }
        function draw() {
          const s = Math.min(c.width / current.width, c.height / current.height);
          g.clearRect(0, 0, c.width, c.height);
          g.strokeStyle = '#888'; g.strokeRect(0, 0, current.width * s, current.height * s);
          g.fillStyle = '#000';
          for (const [x0, z0, x1, z1] of current.walls) g.fillRect(x0 * s, z0 * s, (x1 - x0) * s, (z1 - z0) * s);
          const f = current.frames[frame], tail = Math.max(0, frame - Math.round(1 / current.dt));
          current.radii.forEach((r, i) => {
            const colour = current.kinds[i] === 'static' ? '#999' : current.kinds[i] === 'Direct' ? '#1f6fd1' : '#d9710c';
            g.strokeStyle = colour; g.beginPath();
            for (let k = tail; k <= frame; k++) g.lineTo(current.frames[k][2 * i] * s, current.frames[k][2 * i + 1] * s);
            g.stroke();
            g.fillStyle = colour + '66'; g.beginPath(); g.arc(f[2 * i] * s, f[2 * i + 1] * s, r * s, 0, 7); g.fill(); g.stroke();
            g.fillStyle = '#111'; g.fillText(i, f[2 * i] * s - 3, f[2 * i + 1] * s + 3);
          });
          slider.value = frame;
          document.getElementById('clock').textContent = (frame * current.dt).toFixed(1) + ' s';
        }
        run.onchange = () => load(+run.value);
        play.onclick = () => { playing = !playing; play.textContent = playing ? 'Pause' : 'Play'; };
        slider.oninput = () => { playing = false; play.textContent = 'Play'; frame = +slider.value; draw(); };
        function tick(now) {
          if (playing && now - last >= current.dt * 1000) { last = now; frame = (frame + 1) % current.frames.length; draw(); }
          requestAnimationFrame(tick);
        }
        load(0); requestAnimationFrame(tick);
        </script>
        """;
}
