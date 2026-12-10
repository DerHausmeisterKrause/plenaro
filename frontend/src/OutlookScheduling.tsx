import {useEffect,useState} from 'react';
import {readOutlookAvailability,searchOutlookPeople,type OutlookPerson,type OutlookSchedule} from './graphApi';

export function ParticipantInput({label,value,onChange}:{label:string;value:string;onChange:(value:string)=>void}){
  const [active,setActive]=useState(false);
  const [result,setResult]=useState<{query:string;people:OutlookPerson[];error?:string}|null>(null);
  const query=value.split(/[;,]/).at(-1)?.trim()??'';
  useEffect(()=>{
    if(!active||query.length<2||query.length>100)return;
    const controller=new AbortController();
    const timer=setTimeout(()=>{
      void searchOutlookPeople(query,controller.signal).then(people=>{
        if(!controller.signal.aborted)setResult({query,people});
      }).catch(e=>{if(!controller.signal.aborted)setResult({query,people:[],error:e instanceof Error?e.message:'Adressbuch nicht verfügbar.'});});
    },350);
    return ()=>{clearTimeout(timer);controller.abort();};
  },[active,query]);
  function select(person:OutlookPerson){
    const previous=value.split(/[;,]/).slice(0,-1).join('; ').trim();
    onChange((previous?previous+'; ':'')+person.email+'; ');
    setResult(null);
  }
  return <div className="outlook-people" onFocus={()=>setActive(true)}
    onBlur={e=>{if(!e.currentTarget.contains(e.relatedTarget))setActive(false);}}>
    <label>{label}<input value={value} onChange={e=>{setResult(null);onChange(e.target.value);}}
      placeholder="Name oder E-Mail suchen; mehrere mit Semikolon" maxLength={12000} autoComplete="off"/></label>
    {active&&query.length>=2&&query.length<=100&&<div className="outlook-people-results">
      {result?.query!==query?<p className="um-hint" role="status">Suche im Adressbuch …</p>:
        result.error?<p className="um-hint" role="status">{result.error}</p>:
        result.people.length===0?<p className="um-hint">Keine Vorschläge. E-Mail manuell eingeben.</p>:
        result.people.map(person=><button type="button" key={person.email} onClick={()=>select(person)}>
          <strong>{person.name||person.email}</strong><span>{person.email}</span>
        </button>)}
    </div>}
  </div>;
}

export function validParticipantAddresses(values:string[]){
  return [...new Set(values.filter(x=>/^[^\s@;]+@[^\s@;]+\.[^\s@;]+$/.test(x)).map(x=>x.toLowerCase()))];
}
type SlotStatus='free'|'busy'|'unknown';
export function commonSlot(slots:(string|null|undefined)[],index:number):SlotStatus{
  if(slots.some(x=>x?.[index]&&'123'.includes(x[index])))return 'busy';
  return slots.length&&slots.every(x=>x?.[index]&&'04'.includes(x[index]))?'free':'unknown';
}
function timeLabel(d:Date){return d.toLocaleTimeString('de-DE',{hour:'2-digit',minute:'2-digit'});}

export function AvailabilityTimeline({emails,day,start,end,allDay,onSelect}:{emails:string[];day:string;start:string;end:string;allDay:boolean;onSelect:(date:Date)=>void}){
  const addresses=validParticipantAddresses(emails);
  const key=addresses.join(';');
  const [loaded,setLoaded]=useState<{key:string;rows:OutlookSchedule[];failed:boolean}|null>(null);
  const [refresh,setRefresh]=useState(0);
  const requestKey=day+'|'+key+'|'+refresh;
  const from=new Date(day+'T00:00:00');
  const to=new Date(from);to.setDate(to.getDate()+1);
  const count=(to.getTime()-from.getTime())/900000;
  const valid=Number.isInteger(count)&&count>=92&&count<=100&&addresses.length<=50;
  useEffect(()=>{
    if(!key||!day||!valid)return;
    const controller=new AbortController();
    const list=key.split(';');
    const timer=setTimeout(()=>{
      const begin=new Date(day+'T00:00:00'),finish=new Date(begin);finish.setDate(finish.getDate()+1);
      const groups=Array.from({length:Math.ceil(list.length/19)},(_,i)=>list.slice(i*19,i*19+19));
      void Promise.all(groups.map((group,i)=>readOutlookAvailability(group,begin,finish,controller.signal,i===0)
        .catch(()=>null))).then(batches=>{
          if(!controller.signal.aborted)setLoaded({key:requestKey,rows:batches.flatMap(x=>x??[]),failed:batches.some(x=>x===null)});
      });
    },350);
    return ()=>{clearTimeout(timer);controller.abort();};
  },[key,day,valid,requestKey]);
  if(!addresses.length)return null;
  if(!valid)return <p className="um-hint">Verfügbarkeit: maximal 50 gültige Teilnehmer und ein gültiges Datum.</p>;
  const current=loaded?.key===requestKey?loaded:null;
  const organizer=current?.rows.find(x=>x.organizer);
  const attendeeSlots=addresses.map(email=>current?.rows.find(x=>!x.organizer&&x.email.toLowerCase()===email)?.slots);
  const slots=[organizer?.slots,...attendeeSlots];
  const first=new Date(start).getTime(),last=new Date(end).getTime();
  const indices=Array.from({length:count},(_,i)=>i);
  const selected=indices.filter(i=>allDay||from.getTime()+i*900000<last&&from.getTime()+(i+1)*900000>first);
  const status=(i:number)=>commonSlot(slots,i);
  const rangeCovered=allDay?start.slice(0,10)===end.slice(0,10):first>=from.getTime()&&last<=to.getTime()&&last>first;
  const selection=selected.length&&rangeCovered?selected.some(i=>status(i)==='busy')?'busy':
    selected.every(i=>status(i)==='free')?'free':'unknown':'unknown';
  const labels=indices.filter(i=>new Date(from.getTime()+i*900000).getMinutes()===0&&new Date(from.getTime()+i*900000).getHours()%6===0);
  function bar(values:(string|null|undefined)[],common=false){
    return <div className="outlook-slots" style={{gridTemplateColumns:'repeat('+count+',minmax(0,1fr))'}}>
      {indices.map(i=>{
        const state=commonSlot(values,i);
        const date=new Date(from.getTime()+i*900000),until=new Date(date.getTime()+900000);
        const title=timeLabel(date)+'–'+timeLabel(until)+': '+(state==='free'?'Frei':state==='busy'?'Belegt':'Unbekannt');
        const duration=last-first;
        const fits=common&&!allDay&&Number.isFinite(duration)&&duration>0&&date.getTime()+duration<=to.getTime()&&
          Array.from({length:Math.ceil(duration/900000)},(_,j)=>i+j).every(j=>status(j)==='free');
        const cls='outlook-slot '+state+(selected.includes(i)?' selected':'');
        return fits?<button type="button" key={i} className={cls} title={title+' – Beginn auswählen'}
          aria-label={'Terminbeginn '+timeLabel(date)} onClick={()=>onSelect(date)}/>:<span key={i} className={cls} title={title} aria-label={title}/>;
      })}
    </div>;
  }
  return <section className="outlook-scheduling" aria-label="Teilnehmerverfügbarkeit">
    <div className="outlook-scheduling-heading"><strong>Teilnehmerverfügbarkeit · {day.split('-').reverse().join('.')}</strong>
      <button className="button button-secondary" type="button" onClick={()=>setRefresh(x=>x+1)}>Aktualisieren</button></div>
    <p className="um-hint">Grün: frei · Rot: belegt / Vorbehalt / außer Haus · Grau: unbekannt. Nur Kalenderstatus, keine Termininhalte.</p>
    {!current&&<p role="status" className="um-hint">Verfügbarkeit wird geladen …</p>}
    {current?.failed&&<p role="status" className="um-hint">Einige Kalender sind nicht abrufbar. Unbekannte Zeiten bleiben grau.</p>}
    <div className="outlook-timeline-scroll">
      <div className="outlook-timeline">
        <div className="outlook-axis">{labels.map(i=><span key={i} style={{left:(i/count*100)+'%'}}>{timeLabel(new Date(from.getTime()+i*900000))}</span>)}<span style={{right:0}}>24:00</span></div>
        <div><div className="outlook-timeline-name">Ich (Organisator){!organizer?.slots?' · unbekannt':''}</div>{bar([organizer?.slots])}</div>
        {addresses.map((email,i)=><div key={email}><div className="outlook-timeline-name">{email}{!attendeeSlots[i]?' · unbekannt':''}</div>{bar([attendeeSlots[i]])}</div>)}
        <div><strong>Alle Teilnehmer inkl. Organisator</strong>{bar(slots,true)}</div>
      </div>
    </div>
    <p role="status" className="um-hint">{selection==='free'?'Gewählte Zeit: alle Teilnehmer einschließlich Organisator frei.':selection==='busy'?'Gewählte Zeit: mindestens ein Teilnehmer belegt.':'Gewählte Zeit: Verfügbarkeit nicht vollständig bestätigt.'}
      {' '}Freie passende Startzeiten in der gemeinsamen Zeile sind anklickbar. Lokale, nicht mit Outlook synchronisierte Aufgaben separat prüfen.</p>
  </section>;
}
