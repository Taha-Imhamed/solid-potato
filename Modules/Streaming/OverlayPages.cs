namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>
/// The overlay pages served to OBS browser sources. Self-contained (inline CSS + JS, no external
/// requests except Twitch's emote/badge CDN), transparent backgrounds, themed by query parameters:
///   all:        accent=RRGGBB, demo=1 (sample data, for positioning)
///   nowplaying: style=card|minimal|bar, pos=tl|tr|bl|br|tc|bc, hide=1 (hide while paused), scale=0.5..3
///   keys:       pos=..., max=1..8, scale
///   chat:       fade=seconds (0 = keep), max=1..50, bubbles=0|1, scale
/// </summary>
internal static class OverlayPages
{
    private const string Shared = """
        <meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>
          *{box-sizing:border-box}
          html,body{margin:0;height:100%;background:transparent;overflow:hidden;
            font-family:"Segoe UI Variable Display","Segoe UI",system-ui,sans-serif;color:#fff;-webkit-font-smoothing:antialiased}
          :root{--accent:#6c7bff;--scale:1}
          .stage{position:fixed;inset:0;padding:calc(24px*var(--scale));display:flex;pointer-events:none}
          .pos-tl{align-items:flex-start;justify-content:flex-start}.pos-tr{align-items:flex-start;justify-content:flex-end}
          .pos-bl{align-items:flex-end;justify-content:flex-start}.pos-br{align-items:flex-end;justify-content:flex-end}
          .pos-tc{align-items:flex-start;justify-content:center}.pos-bc{align-items:flex-end;justify-content:center}
        </style>
        <script>
          const Q=new URLSearchParams(location.search);
          const param=(k,d)=>Q.has(k)?Q.get(k):d;
          const accent=/^[0-9a-fA-F]{6}$/.test(param('accent',''))?'#'+param('accent',''):null;
          if(accent)document.documentElement.style.setProperty('--accent',accent);
          const scale=Math.min(3,Math.max(0.5,parseFloat(param('scale','1'))||1));
          document.documentElement.style.setProperty('--scale',scale);
          const esc=(s)=>String(s??'').replace(/[&<>"']/g,(c)=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
          const DEMO=param('demo','0')==='1';
        </script>
        """;

    public static string Index(int port) => $$"""
        <!DOCTYPE html><html><head><meta charset="utf-8"><title>MultiKey overlays</title>
        <style>body{font:14px "Segoe UI",sans-serif;background:#0b0d12;color:#e9ecf3;padding:32px}a{color:#b3bbff}code{color:#9aa2b4}</style>
        </head><body><h2>MultiKey Dashboard overlays</h2>
        <p>Add these as OBS <b>Browser</b> sources:</p><ul>
        <li><a href="/overlay/nowplaying?demo=1">/overlay/nowplaying</a> <code>http://127.0.0.1:{{port}}/overlay/nowplaying</code></li>
        <li><a href="/overlay/keys?demo=1">/overlay/keys</a> <code>http://127.0.0.1:{{port}}/overlay/keys</code></li>
        <li><a href="/overlay/chat?demo=1">/overlay/chat</a> <code>http://127.0.0.1:{{port}}/overlay/chat</code></li>
        </ul></body></html>
        """;

    public const string NowPlaying = "<!DOCTYPE html><html><head><title>Now playing</title>" + Shared + """
        <style>
          .np{position:relative;display:flex;align-items:center;gap:calc(14px*var(--scale));pointer-events:none;
            opacity:0;transform:translateY(calc(16px*var(--scale))) scale(.98);transition:opacity .5s ease,transform .5s cubic-bezier(.2,.8,.2,1)}
          .pos-tl .np,.pos-tr .np,.pos-tc .np{transform:translateY(calc(-16px*var(--scale))) scale(.98)}
          .np.show{opacity:1;transform:none !important}
          .cover{position:relative;flex:none;width:calc(76px*var(--scale));height:calc(76px*var(--scale));border-radius:calc(12px*var(--scale));
            overflow:hidden;background:linear-gradient(135deg,var(--accent),#1f2431);box-shadow:0 8px 24px rgba(0,0,0,.45)}
          .cover img{position:absolute;inset:0;width:100%;height:100%;object-fit:cover;transition:opacity .6s ease}
          .cover svg{position:absolute;inset:28%;width:44%;height:44%;color:rgba(255,255,255,.85)}
          .meta{min-width:0;max-width:calc(360px*var(--scale))}
          .label{display:flex;align-items:center;gap:6px;font-size:calc(10.5px*var(--scale));font-weight:700;letter-spacing:.12em;text-transform:uppercase;color:var(--accent);filter:brightness(1.35)}
          .eq{display:inline-flex;align-items:flex-end;gap:2px;height:calc(10px*var(--scale))}
          .eq i{display:block;width:calc(2.5px*var(--scale));background:currentColor;border-radius:1px;animation:eq 1s ease-in-out infinite}
          .eq i:nth-child(2){animation-delay:-.4s}.eq i:nth-child(3){animation-delay:-.7s}
          .paused .eq i{animation:none;height:30%}
          @keyframes eq{0%,100%{height:25%}50%{height:100%}}
          .title{margin-top:3px;font-size:calc(18px*var(--scale));font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;text-shadow:0 1px 3px rgba(0,0,0,.5)}
          .artist{margin-top:1px;font-size:calc(13.5px*var(--scale));color:rgba(255,255,255,.78);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;text-shadow:0 1px 3px rgba(0,0,0,.5)}
          .bar{margin-top:calc(9px*var(--scale));height:calc(4px*var(--scale));border-radius:4px;background:rgba(255,255,255,.18);overflow:hidden}
          .bar span{display:block;height:100%;width:0;background:var(--accent);border-radius:inherit;transition:width .9s linear}
          .times{display:flex;justify-content:space-between;margin-top:4px;font-size:calc(10.5px*var(--scale));color:rgba(255,255,255,.6);font-variant-numeric:tabular-nums}
          /* card */
          .style-card .np{padding:calc(12px*var(--scale)) calc(18px*var(--scale)) calc(12px*var(--scale)) calc(12px*var(--scale));border-radius:calc(18px*var(--scale));
            background:rgba(14,16,22,.82);border:1px solid rgba(255,255,255,.08);box-shadow:0 18px 50px rgba(0,0,0,.45);backdrop-filter:blur(12px);min-width:calc(320px*var(--scale))}
          .style-card .np::before{content:"";position:absolute;left:0;top:14%;bottom:14%;width:3px;border-radius:0 3px 3px 0;background:var(--accent)}
          .style-card .meta{flex:1}
          /* minimal */
          .style-minimal .cover{width:calc(52px*var(--scale));height:calc(52px*var(--scale));border-radius:calc(9px*var(--scale))}
          .style-minimal .bar,.style-minimal .times{display:none}
          /* bar */
          .style-bar .stage{padding:0}
          .style-bar .np{width:100%;padding:calc(10px*var(--scale)) calc(24px*var(--scale));background:linear-gradient(90deg,rgba(10,12,18,.92),rgba(10,12,18,.6));border-top:2px solid var(--accent)}
          .style-bar.pos-tl .np,.style-bar.pos-tr .np,.style-bar.pos-tc .np{border-top:0;border-bottom:2px solid var(--accent)}
          .style-bar .cover{width:calc(46px*var(--scale));height:calc(46px*var(--scale));border-radius:8px}
          .style-bar .meta{flex:1;max-width:none;display:grid;grid-template-columns:auto 1fr;column-gap:16px;align-items:center}
          .style-bar .label{grid-row:span 2}
          .style-bar .bar{grid-column:span 2}
          .style-bar .times{display:none}
        </style></head><body>
        <div class="stage" id="stage"><div class="np" id="np">
          <div class="cover" id="cover"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/></svg></div>
          <div class="meta"><div class="label"><span class="eq"><i></i><i></i><i></i></span><span id="label">Now playing</span></div>
            <div class="title" id="title"></div><div class="artist" id="artist"></div>
            <div class="bar"><span id="fill"></span></div><div class="times"><span id="pos"></span><span id="dur"></span></div></div>
        </div></div>
        <script>
          const style=['card','minimal','bar'].includes(param('style','card'))?param('style','card'):'card';
          const pos=['tl','tr','bl','br','tc','bc'].includes(param('pos','bl'))?param('pos','bl'):'bl';
          const hidePaused=param('hide','1')!=='0';
          document.body.className='style-'+style+' pos-'+pos;
          document.getElementById('stage').className='stage pos-'+pos;
          const np=document.getElementById('np');
          let cur=null, base=0, baseAt=0, hideTimer=0, lastCover='';
          const fmt=(ms)=>{if(!(ms>0))return '0:00';const s=Math.floor(ms/1000);return Math.floor(s/60)+':'+String(s%60).padStart(2,'0');};
          function setCover(url){
            const box=document.getElementById('cover');
            if(url===lastCover)return; lastCover=url||'';
            box.querySelectorAll('img').forEach((old)=>{old.style.opacity='0';setTimeout(()=>old.remove(),700);});
            if(!url)return;
            const img=new Image(); img.style.opacity='0'; img.onload=()=>{img.style.opacity='1';}; img.src=url; box.appendChild(img);
          }
          function apply(p){
            const changed=!cur||cur.title!==p.title||cur.artist!==p.artist;
            cur=p; base=p.positionMs||0; baseAt=performance.now();
            if(!p.title){np.classList.remove('show');return;}
            if(changed&&np.classList.contains('show')){np.classList.remove('show');setTimeout(()=>fill(p),350);}else fill(p);
          }
          function fill(p){
            document.getElementById('title').textContent=p.title;
            document.getElementById('artist').textContent=p.artist||p.appName||'';
            document.getElementById('label').textContent=p.playing?'Now playing':'Paused';
            np.classList.toggle('paused',!p.playing);
            setCover(p.cover);
            clearTimeout(hideTimer);
            np.classList.add('show');
            if(!p.playing&&hidePaused)hideTimer=setTimeout(()=>np.classList.remove('show'),4000);
            tick();
          }
          function tick(){
            if(!cur||!cur.title)return;
            let p=base+(cur.playing?performance.now()-baseAt:0);
            const d=cur.durationMs||0; if(d>0)p=Math.min(p,d);
            document.getElementById('fill').style.width=d>0?(p/d*100).toFixed(2)+'%':'0%';
            document.getElementById('pos').textContent=fmt(p);
            document.getElementById('dur').textContent=d>0?fmt(d):'';
          }
          setInterval(tick,1000);
          if(DEMO){apply({title:'Midnight City',artist:'M83',playing:true,positionMs:84000,durationMs:243000,cover:''});}
          else{const es=new EventSource('/events/nowplaying');es.addEventListener('nowplaying',(e)=>apply(JSON.parse(e.data)));}
        </script></body></html>
        """;

    public const string Keys = "<!DOCTYPE html><html><head><title>Keys</title>" + Shared + """
        <style>
          .keys{display:flex;flex-direction:column;gap:calc(8px*var(--scale))}
          .pos-tl .keys,.pos-bl .keys{align-items:flex-start}.pos-tr .keys,.pos-br .keys{align-items:flex-end}.pos-tc .keys,.pos-bc .keys{align-items:center}
          .pos-bl .keys,.pos-br .keys,.pos-bc .keys{flex-direction:column-reverse}
          .k{display:flex;gap:calc(6px*var(--scale));align-items:center;padding:calc(8px*var(--scale)) calc(12px*var(--scale));border-radius:calc(14px*var(--scale));
            background:rgba(14,16,22,.84);border:1px solid rgba(255,255,255,.09);box-shadow:0 12px 30px rgba(0,0,0,.4);
            animation:pop .28s cubic-bezier(.2,.9,.3,1.3) both}
          .k.out{animation:out .45s ease forwards}
          .cap{min-width:calc(34px*var(--scale));padding:calc(6px*var(--scale)) calc(11px*var(--scale));border-radius:calc(8px*var(--scale));text-align:center;
            font-size:calc(17px*var(--scale));font-weight:700;background:linear-gradient(180deg,#2a3040,#1d2230);border:1px solid rgba(255,255,255,.12);
            border-bottom:3px solid var(--accent);box-shadow:inset 0 1px 0 rgba(255,255,255,.08)}
          .plus{color:rgba(255,255,255,.45);font-weight:700;font-size:calc(14px*var(--scale))}
          .count{margin-left:4px;font-size:calc(12px*var(--scale));font-weight:700;color:var(--accent);filter:brightness(1.4)}
          @keyframes pop{from{opacity:0;transform:translateY(8px) scale(.9)}to{opacity:1;transform:none}}
          @keyframes out{to{opacity:0;transform:scale(.94)}}
        </style></head><body>
        <div class="stage" id="stage"><div class="keys" id="keys"></div></div>
        <script>
          const pos=['tl','tr','bl','br','tc','bc'].includes(param('pos','bc'))?param('pos','bc'):'bc';
          document.getElementById('stage').className='stage pos-'+pos;
          const max=Math.min(8,Math.max(1,parseInt(param('max','4'),10)||4));
          const box=document.getElementById('keys');
          let last=null;
          function show(text){
            text=String(text||'').trim(); if(!text)return;
            if(last&&last.dataset.text===text&&!last.classList.contains('out')){
              const n=(parseInt(last.dataset.n,10)||1)+1; last.dataset.n=n;
              let c=last.querySelector('.count'); if(!c){c=document.createElement('span');c.className='count';last.appendChild(c);}
              c.textContent='x'+n; arm(last); return;
            }
            const el=document.createElement('div'); el.className='k'; el.dataset.text=text; el.dataset.n='1';
            const parts=text.split(/\s*\+\s*(?=.)/);
            el.innerHTML=parts.map((p)=>'<span class="cap">'+esc(p)+'</span>').join('<span class="plus">+</span>');
            box.appendChild(el); last=el; arm(el);
            const live=[...box.children].filter((c)=>!c.classList.contains('out'));
            while(live.length>max){const old=live.shift();old.remove();}
          }
          function arm(el){clearTimeout(el._t);el._t=setTimeout(()=>{el.classList.add('out');setTimeout(()=>el.remove(),500);},2600);}
          if(DEMO){const seq=['Ctrl + C','Ctrl + V','Alt + Tab','F5'];let i=0;show(seq[i++]);setInterval(()=>show(seq[i++%seq.length]),1400);}
          else{const es=new EventSource('/events/keys');es.addEventListener('key',(e)=>show(JSON.parse(e.data).text));}
        </script></body></html>
        """;

    public const string Chat = "<!DOCTYPE html><html><head><title>Chat</title>" + Shared + """
        <style>
          .chat{position:fixed;left:0;right:0;bottom:0;padding:calc(14px*var(--scale));display:flex;flex-direction:column;gap:calc(6px*var(--scale));max-height:100%}
          .m{font-size:calc(15px*var(--scale));line-height:1.45;text-shadow:0 1px 2px rgba(0,0,0,.85),0 0 6px rgba(0,0,0,.5);
            animation:in .35s cubic-bezier(.2,.8,.2,1) both;overflow-wrap:anywhere}
          .bubbles .m{padding:calc(7px*var(--scale)) calc(11px*var(--scale));border-radius:calc(12px*var(--scale));background:rgba(14,16,22,.78);
            border:1px solid rgba(255,255,255,.07);text-shadow:none;align-self:flex-start;max-width:100%}
          .m.hl{border-left:3px solid var(--accent)}
          .m.out{animation:out .6s ease forwards}
          .n{font-weight:700}
          .b{display:inline-flex;align-items:center;vertical-align:-2px;margin-right:4px}
          .b img{width:calc(18px*var(--scale));height:calc(18px*var(--scale))}
          .b span{font-size:calc(9.5px*var(--scale));font-weight:800;letter-spacing:.04em;padding:1px 5px;border-radius:4px;background:var(--accent);color:#fff;text-shadow:none}
          .b span.mod{background:#00ad03}.b span.vip{background:#e005b9}.b span.sub{background:#8205b4}.b span.broadcaster{background:#e91916}
          .e{height:calc(26px*var(--scale));vertical-align:middle;margin:-4px 1px}
          .act{font-style:italic}
          @keyframes in{from{opacity:0;transform:translateX(-10px)}to{opacity:1;transform:none}}
          @keyframes out{to{opacity:0;transform:translateY(-6px)}}
        </style></head><body>
        <div class="chat" id="chat"></div>
        <script>
          const fade=Math.max(0,parseFloat(param('fade','30'))||0);
          const max=Math.min(50,Math.max(1,parseInt(param('max','12'),10)||12));
          const box=document.getElementById('chat');
          if(param('bubbles','1')!=='0')box.classList.add('bubbles');
          const short={broadcaster:'HOST',moderator:'MOD',vip:'VIP',subscriber:'SUB',founder:'SUB',partner:'OK',premium:'PRIME',turbo:'TURBO',staff:'STAFF'};
          const cls={broadcaster:'broadcaster',moderator:'mod',vip:'vip',subscriber:'sub',founder:'sub'};
          function badge(b){
            if(b.image)return '<span class="b"><img src="'+esc(b.image)+'" alt=""></span>';
            const label=short[b.set]; if(!label)return '';
            return '<span class="b"><span class="'+(cls[b.set]||'')+'">'+label+'</span></span>';
          }
          function add(m,animate){
            const el=document.createElement('div'); el.className='m'+(m.highlight?' hl':''); el.dataset.id=m.id; el.dataset.user=m.userId||'';
            if(!animate)el.style.animation='none';
            const color=/^#[0-9a-fA-F]{6}$/.test(m.color||'')?m.color:'#b3bbff';
            const text=(m.parts||[]).map((p)=>p.emote?'<img class="e" src="'+esc(p.emote)+'" alt="'+esc(p.text)+'">':esc(p.text)).join('');
            el.innerHTML=(m.badges||[]).map(badge).join('')+'<span class="n" style="color:'+color+'">'+esc(m.name)+'</span>'
              +(m.action?' ':': ')+'<span class="'+(m.action?'act':'')+'"'+(m.action?' style="color:'+color+'"':'')+'>'+text+'</span>';
            box.appendChild(el);
            while(box.children.length>max)box.firstElementChild.remove();
            if(fade>0)setTimeout(()=>{el.classList.add('out');setTimeout(()=>el.remove(),650);},fade*1000);
          }
          function remove(key){
            [...box.children].forEach((el)=>{if(key==='*'||el.dataset.id===key||(key.startsWith('user:')&&el.dataset.user===key.slice(5)))el.remove();});
          }
          if(DEMO){
            const demo=[
              {id:'1',name:'StreamFan42',color:'#ff7f50',badges:[{set:'subscriber'}],parts:[{text:'that clutch was insane'}]},
              {id:'2',name:'ModeratorMia',color:'#3ddc97',badges:[{set:'moderator'}],parts:[{text:'Welcome in everyone! Be nice in chat.'}]},
              {id:'3',name:'pixelpanda',color:'#4aa8ff',badges:[],parts:[{text:'what keyboard is that?'}]},
              {id:'4',name:'Caster',color:'#f4b740',badges:[{set:'broadcaster'}],parts:[{text:'Thanks for the follows!'}],highlight:true}];
            demo.forEach((m,i)=>setTimeout(()=>add(m,true),i*500));
          } else {
            const es=new EventSource('/events/chat');
            es.addEventListener('backlog',(e)=>{box.innerHTML='';const list=JSON.parse(e.data);const now=Date.now();
              list.slice(-max).forEach((m)=>{if(fade<=0||now-m.time<fade*1000)add(m,false);});});
            es.addEventListener('message',(e)=>add(JSON.parse(e.data),true));
            es.addEventListener('remove',(e)=>remove(JSON.parse(e.data).key));
          }
        </script></body></html>
        """;
}
