import {useEffect,useState} from 'react';
import {Copy,ShieldCheck,ArrowRightLeft,Trash2,Save} from 'lucide-react';
import {LocalAnonymizer,MAX_TEXT,MAX_OUTPUT,categoryLabels,defaultOptions,secretKinds,type Kind,type Counts} from './anonymizer';
import './anonymizer.css';

const endpoint='/api/v1/settings/anonymizer/terms';
async function loadTerms(signal?:AbortSignal):Promise<string[]>{
  const response=await fetch(endpoint,{credentials:'same-origin',cache:'no-store',signal});
  if(!response.ok)throw new Error('Globale Begriffe konnten nicht geladen werden.');
  const data=await response.json() as {terms:string[]};
  if(!Array.isArray(data.terms)||!data.terms.every(x=>typeof x==='string'))throw new Error('Ungültige Begriffsliste.');
  return data.terms;
}
function splitTerms(text:string){return text.split(/\r?\n/).map(s=>s.trim()).filter(Boolean);}
async function saveTerms(terms:string[]){
  const csrf=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store'});
  if(!csrf.ok)throw new Error('Sicherheitstoken fehlt.');
  const {token}=await csrf.json() as {token:string};
  if(!token)throw new Error('Sicherheitstoken fehlt.');
  const response=await fetch(endpoint,{method:'PUT',credentials:'same-origin',
    headers:{'Content-Type':'application/json','X-CSRF-TOKEN':token},body:JSON.stringify({terms})});
  if(!response.ok)throw new Error('Globale Begriffe konnten nicht gespeichert werden.');
}
export function AnonymizerPage({active,knownName,knownEmail}:{active:boolean;knownName:string;knownEmail:string}){
  const [engine]=useState(()=>new LocalAnonymizer());
  const [input,setInput]=useState('');
  const [output,setOutput]=useState('');
  const [personal,setPersonal]=useState('');
  const [global,setGlobal]=useState<string[]|null>(null);
  const [options,setOptions]=useState({...defaultOptions});
  const [stats,setStats]=useState<Counts>({});
  const [ambiguity,setAmbiguity]=useState(0);
  const [count,setCount]=useState(0);
  const [opened,setOpened]=useState(false);
  const [mode,setMode]=useState<'mask'|'restore'>('mask');
  const [error,setError]=useState('');
  const [notice,setNotice]=useState('');
  const [revision,setRevision]=useState(0);
  useEffect(()=>{
    if(!active)return;
    const controller=new AbortController();
    setGlobal(null);setError('');
    void loadTerms(controller.signal).then(v=>{if(!controller.signal.aborted)setGlobal(v);})
      .catch(e=>{if(!controller.signal.aborted)setError(e instanceof Error?e.message:'Begriffe nicht verfügbar.');});
    return()=>controller.abort();
  },[active,revision]);
  function run(next:'mask'|'restore'){
    setError('');setNotice('');setOutput('');setStats({});setAmbiguity(0);setMode(next);
    try{
      if(next==='mask'){
        if(global===null)throw new Error('Globale Begriffsliste zuerst laden.');
        const extra=splitTerms(personal);
        if(extra.length>200||extra.some(x=>x.length>160))throw new Error('Maximal 200 zusätzliche Begriffe mit je 160 Zeichen.');
        setOutput(engine.anonymize(input,[...global,...extra,knownName,knownEmail],options));
      }else{
        if(!engine.entries.length)throw new Error('Keine Zuordnungen vorhanden. Zuerst einen Text anonymisieren.');
        setOutput(engine.restore(input));
      }
      setCount(engine.entries.length);setStats(engine.counts);setAmbiguity(engine.ambiguousRestorations);
    }catch{setCount(engine.entries.length);setStats({});setError('Verarbeitung fehlgeschlagen. Keine Ausgabe erzeugt. Eingabe, Kategorien und Größenlimits prüfen.');}
  }
  async function copy(){
    try{await navigator.clipboard.writeText(output);setNotice('Ausgabe kopiert.');}
    catch{setError('Kopieren nicht möglich. Bitte Ausgabe manuell markieren.');}
  }
  function reset(){
    if((count||input||output)&&!window.confirm('Alle Texte und Zuordnungen unwiderruflich löschen?'))return;
    engine.clear();setOpened(false);setInput('');setOutput('');setPersonal('');setCount(0);setStats({});setAmbiguity(0);setError('');setNotice('');setMode('mask');
  }
  if(!active)return null;
  return <div className="page">
    <div className="page-heading"><span className="eyebrow">PLENARO / WERKZEUGE</span>
      <h1>Text-Anonymisierung</h1>
      <p>Texte vor der Verwendung externer KI lokal pseudonymisieren und Antworten anschließend wiederherstellen.</p></div>
    <section className="content-card um-panel anonymizer-panel">
      <div className="um-section-title"><ShieldCheck size={20}/><h2>Lokaler Vorgang · {count} Zuordnungen</h2></div>
      <p className="um-hint">Texte und Zuordnungen bleiben im Browser-Arbeitsspeicher. Beim Neuladen, Schließen des Tabs oder Abmelden gehen sie verloren. Keine KI-Anbindung und kein Textversand an Plenaro.</p>
      <p className="um-feedback">Alle aktiven Regeln laufen lokal. Ungewöhnliche Formate, unmarkierte Geheimnisse und Namen können unerkannt bleiben. Prüfe jede Ausgabe vor Weitergabe. Reversible Pseudonymisierung ist keine garantierte Anonymisierung. Bei gleicher Ersatzkennung für unterschiedliche Schreibweisen ist deren Reihenfolge nach KI-Änderungen nicht sicher rekonstruierbar.</p>
      <div className="classic-wpf-actions">
        <button className="button button-secondary" type="button" onClick={reset}><Trash2 size={16}/>Neuer Vorgang / alles löschen</button>
        <button className="button button-secondary" type="button" onClick={()=>setRevision(x=>x+1)}>Globale Begriffe neu laden</button>
      </div>
      <p role="status">{global===null?'Globale Begriffe werden benötigt.':global.length+' globale Begriffe geladen.'}</p>
      <div className="anonymizer-grid">
        <div className="um-form">
          <label htmlFor="anon-input">Eingabe – Originaltext oder KI-Antwort</label>
          <textarea id="anon-input" rows={18} value={input}
            spellCheck={false} autoComplete="off" autoCorrect="off" onChange={e=>{setInput(e.target.value);setOutput('');setNotice('');setStats({});setAmbiguity(0);}} placeholder="Text oder Logs hier einfügen …"/>
          <div className="classic-wpf-actions">
            <button className="button button-primary" type="button" disabled={!input||global===null||input.length>MAX_TEXT} onClick={()=>run('mask')}>Anonymisieren</button>
            <button className="button button-secondary" type="button" disabled={!input||!count||input.length>MAX_OUTPUT} onClick={()=>run('restore')}><ArrowRightLeft size={16}/>Wiederherstellen</button>
          </div>
        </div>
        <div className="um-form">
          <label htmlFor="anon-output">Ausgabe – {mode==='mask'?'pseudonymisiert':'wiederhergestellt'}</label>
          <textarea id="anon-output" rows={18} value={output} readOnly spellCheck={false} autoComplete="off"/>
          <button className="button button-secondary" type="button" disabled={!output} onClick={()=>void copy()}><Copy size={16}/>Ausgabe kopieren</button>
        </div>
      </div>
      {input.length>MAX_TEXT&&<p className="um-hint">Für Anonymisierung sind maximal {MAX_TEXT.toLocaleString('de-DE')} Zeichen zulässig. Längere pseudonymisierte Antworten können wiederhergestellt werden.</p>}
      <details className="anon-options" open><summary>Erkennungskategorien ({Object.values(options).filter(Boolean).length} aktiv)</summary>
        <div className="classic-wpf-actions">
          <button type="button" className="button button-secondary" onClick={()=>{setOptions({...defaultOptions});setOutput('');setStats({});setAmbiguity(0);}}>Standard wiederherstellen</button>
        </div>
        <div className="anon-category-grid">{(Object.keys(categoryLabels) as Kind[]).map(kind=>
          <label key={kind}><input type="checkbox" checked={options[kind]} onChange={e=>{
            setOptions(o=>({...o,[kind]:e.target.checked}));setOutput('');setStats({});setAmbiguity(0);
          }}/>{categoryLabels[kind]}{secretKinds.has(kind)&&<small>sensibel</small>}</label>
        )}</div>
        {[...secretKinds].some(kind=>!options[kind])&&<p role="alert" className="um-feedback failure">Achtung: Sicherheitskritische Kategorien sind deaktiviert. Vertrauliche Werte können in der Ausgabe verbleiben.</p>}
      </details>
      {Object.keys(stats).length>0&&<section aria-label="Ersetzungen je Kategorie" className="anon-stats"><h3>{mode==='mask'?'Anonymisierte':'Wiederhergestellte'} Fundstellen · {Object.values(stats).reduce((a,b)=>a+(b??0),0)}</h3>
        <div className="anon-category-grid">{(Object.keys(categoryLabels) as Kind[]).filter(k=>stats[k]).map(k=><div key={k}>{categoryLabels[k]} <strong>{stats[k]}</strong></div>)}</div>
      </section>}
      {ambiguity>0&&<p role="status" className="um-feedback">Bei {ambiguity} Fundstellen existieren mehrere Originalschreibweisen. Reihenfolge des letzten Ausgangstextes beziehungsweise erste bekannte Schreibweise verwendet. Bitte prüfen.</p>}
      <div className="um-form">
        <label htmlFor="anon-personal">Zusätzliche Begriffe für diesen Vorgang (ein Begriff je Zeile)</label>
        <textarea id="anon-personal" rows={4} maxLength={32200} value={personal} spellCheck={false} autoComplete="off" onChange={e=>{setPersonal(e.target.value);setOutput('');setStats({});setAmbiguity(0);}}/>
      </div>
      {error&&<p role="alert" className="um-feedback failure">{error}</p>}
      {notice&&<p role="status" className="um-feedback success">{notice}</p>}
      {count>0&&<details open={opened} onToggle={e=>setOpened(e.currentTarget.open)}><summary>Lokale Zuordnungen kontrollieren ({count})</summary>
        {opened&&<div className="anonymizer-map">{engine.entries.map(row=><div key={row.alias}><code>{row.original}{row.variants.length>1&&<small> · {row.variants.length} Schreibweisen</small>}</code><span>→</span><code>{row.alias}</code></div>)}</div>}
      </details>}
    </section>
  </div>;
}
export function AnonymizerSettingsPanel(){
  const [text,setText]=useState('');
  const [ready,setReady]=useState(false);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const [notice,setNotice]=useState('');
  useEffect(()=>{
    const controller=new AbortController();
    void loadTerms(controller.signal).then(v=>{if(!controller.signal.aborted){setText(v.join('\n'));setReady(true);}})
      .catch(e=>{if(!controller.signal.aborted)setError(e instanceof Error?e.message:'Laden fehlgeschlagen.');});
    return()=>controller.abort();
  },[]);
  async function save(){
    if(!ready||busy)return;
    setBusy(true);setError('');setNotice('');
    try{
      const terms=splitTerms(text);
      if(terms.length>200||terms.some(x=>x.length>160))throw new Error('Maximal 200 Begriffe mit je 160 Zeichen.');
      await saveTerms(terms);setNotice('Globale Begriffe gespeichert.');
    }catch(e){setError(e instanceof Error?e.message:'Speichern fehlgeschlagen.');}
    finally{setBusy(false);}
  }
  return <section className="content-card um-panel">
    <div className="um-section-title"><ShieldCheck size={20}/><h2>Globale Anonymisierungsbegriffe</h2></div>
    <p>Ein Begriff pro Zeile, z. B. Firmennamen, interne Kürzel, Standorte, Namen oder Hostnamen. Gilt für alle Benutzer; nur Administratoren können die Liste ändern. Alle angemeldeten Benutzer können die Liste lesen. Keine Passwörter oder Geheimnisse eintragen.</p>
    <div className="um-form">
      <label htmlFor="anon-global">Globale Begriffe</label>
      <textarea id="anon-global" rows={12} maxLength={32200} disabled={!ready||busy} value={text} spellCheck={false} autoComplete="off" onChange={e=>setText(e.target.value)}/>
      <button type="button" className="button button-primary" disabled={!ready||busy} onClick={()=>void save()}><Save size={16}/>Speichern</button>
    </div>
    {error&&<p role="alert" className="um-feedback failure">{error}</p>}
    {notice&&<p role="status" className="um-feedback success">{notice}</p>}
  </section>;
}
