import {useEffect,useRef,useState} from 'react';
import {Copy,ShieldCheck,ArrowRightLeft,Trash2,Save} from 'lucide-react';
import {LocalAnonymizer,MAX_TEXT,MAX_OUTPUT,categoryLabels,defaultOptions,secretKinds,type Kind,type Counts} from './anonymizer';
import './anonymizer.css';

type Policy={categories:Record<Kind,boolean>;terms:string[];reversibleSecrets:boolean;accentInsensitive:boolean};
const endpoint='/api/v1/settings/anonymizer/policy';
const keys=Object.keys(categoryLabels) as Kind[];
async function loadPolicy(signal?:AbortSignal):Promise<Policy>{
  const response=await fetch(endpoint,{credentials:'same-origin',cache:'no-store',signal});
  if(!response.ok)throw new Error('Zentrale Richtlinie nicht verfügbar.');
  const d=await response.json() as Policy;
  if(!d||!d.categories||Object.keys(d.categories).length!==keys.length||
    keys.some(k=>typeof d.categories[k]!=='boolean')||
    !Array.isArray(d.terms)||!d.terms.every(x=>typeof x==='string')||
    typeof d.reversibleSecrets!=='boolean'||typeof d.accentInsensitive!=='boolean')
    throw new Error('Ungültige zentrale Richtlinie.');
  return {categories:Object.fromEntries(keys.map(k=>[k,d.categories[k]])) as Record<Kind,boolean>,terms:d.terms,reversibleSecrets:d.reversibleSecrets,accentInsensitive:d.accentInsensitive};
}
const samePolicy=(a:Policy|null,b:Policy)=>a!==null&&JSON.stringify(a)===JSON.stringify(b);
async function savePolicy(policy:Policy){
  const csrf=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store'});
  if(!csrf.ok)throw new Error('Sicherheitstoken fehlt.');
  const {token}=await csrf.json() as {token:string};
  if(!token)throw new Error('Sicherheitstoken fehlt.');
  const response=await fetch(endpoint,{method:'PUT',credentials:'same-origin',
    headers:{'Content-Type':'application/json','X-CSRF-TOKEN':token},body:JSON.stringify(policy)});
  if(!response.ok)throw new Error('Richtlinie konnte nicht gespeichert werden. Gruppen, Varianten und Berechtigung prüfen.');
}
function CategoryList({policy,onChange}:{policy:Policy;onChange?:(kind:Kind,value:boolean)=>void}){
  return <div className="anon-category-grid">{keys.map(kind=><label key={kind}>
    <input type="checkbox" checked={policy.categories[kind]} disabled={!onChange}
      onChange={e=>onChange?.(kind,e.target.checked)}/>{categoryLabels[kind]}{secretKinds.has(kind)&&<small>sensibel</small>}
  </label>)}</div>;
}
export function AnonymizerPage({active,knownName,knownEmail}:{active:boolean;knownName:string;knownEmail:string}){
  const [engine]=useState(()=>new LocalAnonymizer());
  const [input,setInput]=useState('');
  const [output,setOutput]=useState('');
  const [policy,setPolicy]=useState<Policy|null>(null);
  const policyRef=useRef<Policy|null>(null);
  const [busy,setBusy]=useState(false);
  const inFlight=useRef(false);
  const [stats,setStats]=useState<Counts>({});
  const [ambiguity,setAmbiguity]=useState(0);
  const [count,setCount]=useState(0);
  const [opened,setOpened]=useState(false);
  const [mode,setMode]=useState<'mask'|'restore'>('mask');
  const [error,setError]=useState('');
  const [notice,setNotice]=useState('');
  const [revision,setRevision]=useState(0);
  const epoch=useRef(0);
  const policyRequest=useRef(0);
  function invalidate(clearMapping=false){
    epoch.current++;setOutput('');setStats({});setAmbiguity(0);
    if(clearMapping){engine.clear();setCount(0);setOpened(false);}
  }
  function applyPolicy(next:Policy){
    if(!samePolicy(policyRef.current,next)){
      const previous=policyRef.current;
      invalidate(previous!==null);policyRef.current=next;setPolicy(next);
      if(previous)setNotice('Zentrale Richtlinie geändert. Bisherige Zuordnungen verworfen.');
      return false;
    }
    setPolicy(next);return true;
  }
  useEffect(()=>{
    if(!active)return;
    const controller=new AbortController();
    let running=false;
    const reload=async()=>{
      if(running||inFlight.current)return;
      running=true;
      const request=++policyRequest.current;
      try{const p=await loadPolicy(controller.signal);if(!controller.signal.aborted&&!inFlight.current&&request===policyRequest.current)applyPolicy(p);}
      catch{if(!controller.signal.aborted&&!inFlight.current&&request===policyRequest.current){invalidate();setPolicy(null);setError('Zentrale Richtlinie nicht verfügbar. Ausgabe gesperrt.');}}
      finally{running=false;}
    };
    void reload();
    const timer=window.setInterval(()=>void reload(),30_000);
    const focus=()=>void reload();
    window.addEventListener('focus',focus);
    return()=>{controller.abort();window.clearInterval(timer);window.removeEventListener('focus',focus);};
  // Policy state is read through the ref; the component lives across navigation.
  },[active,revision]);
  async function run(next:'mask'|'restore'){
    if(inFlight.current)return;
    inFlight.current=true;setBusy(true);setError('');setNotice('');invalidate();setMode(next);
    const start=epoch.current;
    policyRequest.current++;
    try{
      const latest=await loadPolicy();
      if(start!==epoch.current)return;
      applyPolicy(latest);
      if(next==='mask'){
        setOutput(engine.anonymize(input,latest.terms,latest.categories,{
          reversibleSecrets:latest.reversibleSecrets,accentInsensitive:latest.accentInsensitive,groupTerms:true,
          additionalTerms:[knownName,knownEmail]}));
      }else{
        if(!engine.entries.length)throw new Error('Keine Zuordnungen vorhanden.');
        setOutput(engine.restore(input));
      }
      setCount(engine.entries.length);setStats(engine.counts);setAmbiguity(engine.ambiguousRestorations);
    }catch{invalidate();setCount(engine.entries.length);setError('Verarbeitung fehlgeschlagen. Keine Ausgabe erzeugt. Richtlinie, Eingabe und Größenlimits prüfen.');}
    finally{inFlight.current=false;setBusy(false);}
  }
  async function copy(){
    if(inFlight.current)return;
    inFlight.current=true;setBusy(true);const start=epoch.current;policyRequest.current++;
    try{
      const latest=await loadPolicy();
      if(start!==epoch.current||!applyPolicy(latest))return;
      await navigator.clipboard.writeText(output);setNotice('Ausgabe kopiert.');
    }catch{invalidate();setError('Kopieren gesperrt. Richtlinie oder Zwischenablage nicht verfügbar.');}
    finally{inFlight.current=false;setBusy(false);}
  }
  function reset(){
    if((count||input||output)&&!window.confirm('Alle Texte und Zuordnungen löschen?'))return;
    invalidate(true);setInput('');setError('');setNotice('');setMode('mask');
  }
  if(!active)return null;
  return <div className="page">
    <div className="page-heading"><span className="eyebrow">PLENARO / WERKZEUGE</span>
      <h1>Text-Anonymisierung</h1>
      <p>Texte vor externer KI lokal pseudonymisieren und nicht dauerhaft entfernte Werte wiederherstellen.</p></div>
    <section className="content-card um-panel anonymizer-panel">
      <div className="um-section-title"><ShieldCheck size={20}/><h2>Lokaler Vorgang · {count} Zuordnungen</h2></div>
      <p className="um-hint">Nur die zentrale Richtlinie wird geladen. Texte und Zuordnungen bleiben im Browser-Arbeitsspeicher. Keine KI-Anbindung, kein Textversand. Beim Neuladen oder Abmelden gehen Zuordnungen verloren.</p>
      <p className="um-feedback">Prüfe jede Ausgabe. Unbekannte Geheimnisse, Personen und Formate können unerkannt bleiben. Ein Browserwerkzeug kann manuelles Kopieren von Originaltext außerhalb des Werkzeugs nicht verhindern.</p>
      <div className="classic-wpf-actions">
        <button className="button button-secondary" type="button" disabled={busy} onClick={reset}><Trash2 size={16}/>Neuer Vorgang / alles löschen</button>
        <button className="button button-secondary" type="button" disabled={busy} onClick={()=>{invalidate();setRevision(x=>x+1);}}>Richtlinie neu laden</button>
      </div>
      <p role="status">{policy===null?'Zentrale Richtlinie wird benötigt.':policy.terms.length+' globale Begriffsgruppen · zentral verwaltet'}</p>
      {policy&&!policy.reversibleSecrets&&<p className="um-hint">Geheimnisse werden ohne Rückzuordnung ersetzt. Gleiche Geheimwerte erhalten innerhalb einer Verarbeitung denselben Ersatz. Die Eingabe selbst bleibt bis zum Löschen im Arbeitsspeicher. Ersatz-IP-Adressen bei CIDR können außerhalb reservierter Beispielnetze liegen und sind keine Verbindungsziele.</p>}
      {mode==='restore'&&output&&<p className="um-feedback">Wiederhergestellte Ausgabe enthält Originalwerte. Nicht an externe KI weitergeben.</p>}
      <div className="anonymizer-grid">
        <div className="um-form">
          <label htmlFor="anon-input">Eingabe – Originaltext oder KI-Antwort</label>
          <textarea id="anon-input" rows={18} value={input} spellCheck={false} autoComplete="off" autoCorrect="off"
            onChange={e=>{setInput(e.target.value);invalidate();setNotice('');}} placeholder="Text oder Logs hier einfügen …"/>
          <div className="classic-wpf-actions">
            <button className="button button-primary" type="button" disabled={busy||!input||policy===null||input.length>MAX_TEXT} onClick={()=>void run('mask')}>Anonymisieren</button>
            <button className="button button-secondary" type="button" disabled={busy||!input||policy===null||!count||input.length>MAX_OUTPUT} onClick={()=>void run('restore')}><ArrowRightLeft size={16}/>Wiederherstellen</button>
          </div>
        </div>
        <div className="um-form">
          <label htmlFor="anon-output">Ausgabe – {mode==='mask'?'pseudonymisiert':'wiederhergestellt'}</label>
          <textarea id="anon-output" rows={18} value={output} readOnly spellCheck={false} autoComplete="off"/>
          <button className="button button-secondary" type="button" disabled={busy||!output||policy===null} onClick={()=>void copy()}><Copy size={16}/>Ausgabe kopieren</button>
        </div>
      </div>
      {input.length>MAX_TEXT&&<p className="um-hint">Maximal {MAX_TEXT.toLocaleString('de-DE')} Zeichen pro Anonymisierung.</p>}
      {policy&&<details className="anon-options"><summary>Erkennungskategorien ({Object.values(policy.categories).filter(Boolean).length} aktiv · nur Administration)</summary>
        <CategoryList policy={policy}/>
        {[...secretKinds].some(k=>!policy.categories[k])&&<p role="alert" className="um-feedback failure">Achtung: Die Administration hat sicherheitskritische Kategorien deaktiviert.</p>}
      </details>}
      {Object.keys(stats).length>0&&<section aria-label="Ersetzungen je Kategorie" className="anon-stats"><h3>{mode==='mask'?'Anonymisierte':'Wiederhergestellte'} Fundstellen · {Object.values(stats).reduce((a,b)=>a+(b??0),0)}</h3>
        <div className="anon-category-grid">{keys.filter(k=>stats[k]).map(k=><div key={k}>{categoryLabels[k]} <strong>{stats[k]}</strong></div>)}</div>
      </section>}
      {ambiguity>0&&<p role="status" className="um-feedback">Mehrere Originalschreibweisen bei {ambiguity} Fundstellen. Bitte prüfen.</p>}
      {error&&<p role="alert" className="um-feedback failure">{error}</p>}
      {notice&&<p role="status" className="um-feedback success">{notice}</p>}
      {count>0&&<details open={opened} onToggle={e=>setOpened(e.currentTarget.open)}><summary>Lokale Zuordnungen kontrollieren ({count})</summary>
        {opened&&<div className="anonymizer-map">{engine.entries.map(row=><div key={row.alias}><code>{row.original}{row.variants.length>1&&<small> · {row.variants.length} Schreibweisen</small>}</code><span>→</span><code>{row.alias}</code></div>)}</div>}
      </details>}
    </section>
  </div>;
}
export function AnonymizerSettingsPanel(){
  const [policy,setPolicy]=useState<Policy|null>(null);
  const [text,setText]=useState('');
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const [notice,setNotice]=useState('');
  useEffect(()=>{
    const controller=new AbortController();
    void loadPolicy(controller.signal).then(p=>{if(!controller.signal.aborted){setPolicy(p);setText(p.terms.join('\n'));}})
      .catch(()=>{if(!controller.signal.aborted)setError('Richtlinie konnte nicht geladen werden.');});
    return()=>controller.abort();
  },[]);
  async function save(){
    if(!policy||busy)return;
    setBusy(true);setError('');setNotice('');
    try{
      const terms=text.split(/\r?\n/).map(x=>x.trim()).filter(Boolean);
      await savePolicy({...policy,terms});setNotice('Zentrale Richtlinie gespeichert.');
    }catch(e){setError(e instanceof Error?e.message:'Speichern fehlgeschlagen.');}
    finally{setBusy(false);}
  }
  return <section className="content-card um-panel">
    <div className="um-section-title"><ShieldCheck size={20}/><h2>Zentrale Anonymisierungsrichtlinie</h2></div>
    <p>Gilt für alle Benutzer. Nur Administratoren dürfen Einstellungen ändern. Die Begriffe sind für angemeldete Benutzer lesbar; keine echten Geheimnisse hinterlegen.</p>
    {policy&&<fieldset disabled={busy} className="um-form" style={{border:0,padding:0}}>
      <CategoryList policy={policy} onChange={(kind,value)=>setPolicy(p=>p&&({...p,categories:{...p.categories,[kind]:value}}))}/>
      <button type="button" className="button button-secondary" onClick={()=>setPolicy(p=>p&&({...p,categories:{...defaultOptions},reversibleSecrets:false,accentInsensitive:true}))}>Sichere Standardwerte</button>
      {[...secretKinds].some(k=>!policy.categories[k])&&<p role="alert" className="um-feedback failure">Sicherheitskritische Kategorien sind deaktiviert.</p>}
      <label><input type="checkbox" checked={policy.reversibleSecrets} onChange={e=>setPolicy({...policy,reversibleSecrets:e.target.checked})}/> Geheimnisse ausnahmsweise wiederherstellbar machen (nur Browser-RAM)</label>
      <label><input type="checkbox" checked={policy.accentInsensitive} onChange={e=>setPolicy({...policy,accentInsensitive:e.target.checked})}/> Globale Begriffe auch ohne Umlaute/Akzente erkennen</label>
      <label htmlFor="anon-global">Globale Begriffe und Varianten (eine Gruppe pro Zeile, Varianten mit | trennen)</label>
      <textarea id="anon-global" rows={12} maxLength={201000} value={text} spellCheck={false} autoComplete="off" onChange={e=>setText(e.target.value)}
        placeholder={'Beispielorganisation | Beispiel-Organisation | BO\nMusterstraße | Musterstrasse'}/>
      <button type="button" className="button button-primary" disabled={busy} onClick={()=>void save()}><Save size={16}/>Speichern</button>
    </fieldset>}
    {error&&<p role="alert" className="um-feedback failure">{error}</p>}
    {notice&&<p role="status" className="um-feedback success">{notice}</p>}
  </section>;
}
