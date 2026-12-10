import {useEffect,useRef,useState,type FormEvent} from 'react';
import {CalendarPlus,Send,X} from 'lucide-react';
import {AppointmentError,createOutlookAppointment} from './graphApi';
import {ParticipantInput,AvailabilityTimeline} from './OutlookScheduling';
import {localDate} from './tasksApi';

function localInput(date:Date){
  return localDate(date)+'T'+String(date.getHours()).padStart(2,'0')+':'+String(date.getMinutes()).padStart(2,'0');
}
function clockDate(value:string){
  const parsed=new Date(value);
  // Reject DST gaps/invalid input rather than silently shifting it.
  if(!Number.isFinite(parsed.getTime())||localInput(parsed)!==value)throw new Error('Ungültige lokale Uhrzeit.');
  return parsed;
}
function nextDate(value:string){
  const day=new Date(value+'T12:00:00');
  if(!Number.isFinite(day.getTime())||localDate(day)!==value)throw new Error('Ungültiges Datum.');
  day.setDate(day.getDate()+1);return localDate(day);
}
function addresses(value:string){return [...new Set(value.split(/[;,\s]+/).filter(Boolean))];}

export function OutlookAppointmentDialog({day,hour,minute,onClose,onCreated}:{
  day:string;hour:number;minute:number;onClose:()=>void;onCreated:()=>void;
}){
  const initial=new Date(day+'T00:00:00');initial.setHours(hour,minute);
  const [subject,setSubject]=useState('');
  const [start,setStart]=useState(()=>localInput(initial));
  const [end,setEnd]=useState(()=>localInput(new Date(initial.getTime()+30*60000)));
  const [allDay,setAllDay]=useState(false);
  const [required,setRequired]=useState('');
  const [optional,setOptional]=useState('');
  const [location,setLocation]=useState('');
  const [description,setDescription]=useState('');
  const [availability,setAvailability]=useState('busy');
  const [reminder,setReminder]=useState('15');
  const [teams,setTeams]=useState(false);
  const [busy,setBusy]=useState(false);
  const [uncertain,setUncertain]=useState(false);
  const [error,setError]=useState('');
  const transaction=useRef<string|null>(null);
  const submitting=useRef(false);
  const modal=useRef<HTMLDialogElement>(null);
  const subjectRef=useRef<HTMLInputElement>(null);
  useEffect(()=>{
    const dialog=modal.current;
    if(dialog&&!dialog.open){
      if(typeof dialog.showModal==='function')dialog.showModal();
      else dialog.setAttribute('open','');
    }
    subjectRef.current?.focus();
  },[]);
  const invited=addresses(required).length+addresses(optional).length>0;
  function changeStart(value:string){
    setStart(value);
    if(!value)return;
    if(allDay){if(!end||end.slice(0,10)<value.slice(0,10))setEnd(value);return;}
    const previous=new Date(start),previousEnd=new Date(end),next=new Date(value);
    const duration=previousEnd.getTime()-previous.getTime();
    if(Number.isFinite(next.getTime()))
      setEnd(localInput(new Date(next.getTime()+(duration>0?duration:30*60000))));
  }
  async function submit(event:FormEvent){
    event.preventDefault();
    if(submitting.current||uncertain)return;
    setError('');
    submitting.current=true;setBusy(true);
    try{
      const from=allDay?start.slice(0,10):clockDate(start).toISOString();
      const until=allDay?nextDate(end.slice(0,10)):clockDate(end).toISOString();
      if(from>=until)throw new Error('Das Ende muss nach dem Beginn liegen.');
      if(!subject.trim())throw new Error('Bitte einen Betreff eingeben.');
      transaction.current??=crypto.randomUUID();
      await createOutlookAppointment({transactionId:transaction.current,subject:subject.trim(),
        start:from,end:until,isAllDay:allDay,location,description,showAs:availability,
        reminderMinutes:reminder===''?null:Number(reminder),requiredAttendees:addresses(required),
        optionalAttendees:addresses(optional),teamsMeeting:teams});
      onCreated();
    }catch(e){
      setError(e instanceof Error?e.message:'Terminerstellung fehlgeschlagen.');
      if(e instanceof AppointmentError&&e.uncertain)setUncertain(true);
    }finally{submitting.current=false;setBusy(false);}
  }
  return <dialog ref={modal} className="outlook-appointment-dialog" aria-labelledby="outlook-appointment-title"
    onCancel={e=>{e.preventDefault();if(!busy)onClose();}}>
    <form onSubmit={e=>void submit(e)}>
      <header><h2 id="outlook-appointment-title"><CalendarPlus size={20}/> Neuer Outlook-Termin</h2>
        <button type="button" className="icon-button" disabled={busy} onClick={onClose} aria-label="Terminfenster schließen"><X size={20}/></button></header>
      <fieldset disabled={busy||uncertain}>
        <label>Betreff<input ref={subjectRef} value={subject} onChange={e=>setSubject(e.target.value)} required maxLength={250} placeholder="Titel hinzufügen"/></label>
        <ParticipantInput label="Erforderliche Teilnehmer" value={required} onChange={setRequired}/>
        <ParticipantInput label="Optionale Teilnehmer" value={optional} onChange={setOptional}/>
        <p className="um-hint">Mit „Einladung senden“ verschickt Outlook die Besprechung an die eingegebenen Adressen.</p>
        <label className="outlook-check"><input type="checkbox" checked={allDay} onChange={e=>setAllDay(e.target.checked)}/> Ganztägig</label>
        <div className="outlook-appointment-row">
          <label>Beginndatum<input type="date" value={start.slice(0,10)} onChange={e=>changeStart(e.target.value?e.target.value+'T'+(start.slice(11)||'09:00'):'')} required/></label>
          {!allDay&&<label>Von<input type="time" value={start.slice(11)} onChange={e=>changeStart(start.slice(0,10)+'T'+e.target.value)} required/></label>}
        </div>
        <div className="outlook-appointment-row">
          <label>Enddatum<input type="date" value={end.slice(0,10)} onChange={e=>setEnd(e.target.value?e.target.value+'T'+(end.slice(11)||'09:30'):'')} required/></label>
          {!allDay&&<label>Bis<input type="time" value={end.slice(11)} onChange={e=>setEnd(end.slice(0,10)+'T'+e.target.value)} required/></label>}
        </div>
        <AvailabilityTimeline emails={[...addresses(required),...addresses(optional)]} day={start.slice(0,10)}
          start={start} end={end} allDay={allDay} onSelect={date=>changeStart(localInput(date))}/>
        <label>Ort<input value={location} onChange={e=>setLocation(e.target.value)} maxLength={250} placeholder="Besprechungsraum oder Ort"/></label>
        <label className="outlook-check"><input type="checkbox" checked={teams} onChange={e=>setTeams(e.target.checked)}/> Teams-Besprechung (wenn im Microsoft-Konto verfügbar)</label>
        <div className="outlook-appointment-row">
          <label>Anzeigen als<select value={availability} onChange={e=>setAvailability(e.target.value)}>
            <option value="busy">Beschäftigt</option><option value="free">Frei</option>
            <option value="tentative">Mit Vorbehalt</option><option value="oof">Außer Haus</option>
            <option value="workingElsewhere">An anderem Ort tätig</option>
          </select></label>
          <label>Erinnerung<select value={reminder} onChange={e=>setReminder(e.target.value)}>
            <option value="">Keine</option><option value="0">Zum Beginn</option>
            <option value="5">5 Minuten</option><option value="15">15 Minuten</option><option value="30">30 Minuten</option>
            <option value="60">1 Stunde</option><option value="1440">1 Tag</option>
          </select></label>
        </div>
        <label>Beschreibung<textarea rows={4} value={description} onChange={e=>setDescription(e.target.value)} maxLength={16000} placeholder="Details zum Termin"/></label>
      </fieldset>
      {error&&<p role="alert" className="um-feedback failure">{error}</p>}
      <footer>
        <button type="button" className="button button-secondary" disabled={busy} onClick={onClose}>{uncertain?'Schließen':'Abbrechen'}</button>
        <button type="submit" className="button button-primary" disabled={busy||uncertain||!subject.trim()}><Send size={15}/>{busy?'Wird gespeichert …':invited?'Einladung senden':'Speichern'}</button>
      </footer>
    </form>
  </dialog>;
}
