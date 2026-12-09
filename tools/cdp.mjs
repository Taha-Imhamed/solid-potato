// Usage: node cdp.mjs <port> <out.png|-> "<js expression>" [waitMs]
import { writeFileSync } from 'node:fs';

const [port, out, expr = '0', waitMs = '600'] = process.argv.slice(2);
const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
const page = targets.find((t) => t.type === 'page');
const ws = new WebSocket(page.webSocketDebuggerUrl);
let id = 0;
const pending = new Map();
ws.onmessage = (e) => {
  const msg = JSON.parse(e.data);
  if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id); }
};
const call = (method, params = {}) => new Promise((resolve) => {
  const mid = ++id;
  pending.set(mid, resolve);
  ws.send(JSON.stringify({ id: mid, method, params }));
});
await new Promise((r) => (ws.onopen = r));

const res = await call('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true });
if (res.result?.exceptionDetails) console.log('EXCEPTION', JSON.stringify(res.result.exceptionDetails).slice(0, 800));
else console.log('RESULT', JSON.stringify(res.result?.result?.value ?? null).slice(0, 4000));

await new Promise((r) => setTimeout(r, Number(waitMs)));
if (out !== '-') {
  const shot = await call('Page.captureScreenshot', { format: 'png' });
  writeFileSync(out, Buffer.from(shot.result.data, 'base64'));
  console.log('saved', out);
}
ws.close();
