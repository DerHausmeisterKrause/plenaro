export type GraphStatus = {
  enabled: boolean;
  linked: boolean;
  vaultReady: boolean;
  connected: boolean;
};

export type OutlookEvent = {
  id: string;
  subject: string;
  start: string;
  end: string;
  isAllDay: boolean;
  showAs: string;
  location: string;
  webLink: string | null;
};

export type OutlookWeek = { events: OutlookEvent[]; hasMore: boolean };

export async function graphStatus(): Promise<GraphStatus> {
  const response = await fetch('/api/v1/graph/status', { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error('Outlook-Verbindungsstatus konnte nicht geladen werden.');
  return await response.json() as GraphStatus;
}

export async function readOutlookWeek(start: Date, end: Date): Promise<OutlookWeek> {
  const query = new URLSearchParams({ start: start.toISOString(), end: end.toISOString() });
  const response = await fetch('/api/v1/graph/calendar?' + query.toString(), {
    credentials: 'same-origin', cache: 'no-store',
  });
  if (response.status === 409) throw new Error('Deine Outlook-Berechtigung ist abgelaufen. Bitte erneut verbinden.');
  if (!response.ok) throw new Error('Outlook-Termine konnten nicht geladen werden.');
  return await response.json() as OutlookWeek;
}

export async function disconnectOutlook(): Promise<void> {
  const tokenResponse = await fetch('/api/v1/auth/csrf', { credentials: 'same-origin', cache: 'no-store' });
  if (!tokenResponse.ok) throw new Error('Sicherheitstoken konnte nicht geladen werden.');
  const { token } = await tokenResponse.json() as { token: string };
  const response = await fetch('/api/v1/graph/disconnect', {
    method: 'POST', credentials: 'same-origin',
    headers: { 'X-CSRF-TOKEN': token },
  });
  if (!response.ok) throw new Error('Outlook-Verbindung konnte nicht getrennt werden.');
}

export async function queueSegmentCalendar(kind:'task'|'ticket',id:string):Promise<void>{
  const csrf=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store'});
  if(!csrf.ok)throw new Error('Sicherheitstoken nicht verfügbar.');
  const {token}=await csrf.json() as {token:string};
  const response=await fetch('/api/v1/graph/segments/'+kind+'/'+encodeURIComponent(id)+'/sync',{
    method:'POST',credentials:'same-origin',headers:{'X-CSRF-TOKEN':token}
  });
  if(!response.ok)throw new Error('Outlook-Synchronisierung konnte nicht vorgemerkt werden.');
}
export async function segmentCalendarStatus():Promise<{pending:number;errors:number}>{
  const response=await fetch('/api/v1/graph/segments/status',{credentials:'same-origin',cache:'no-store'});
  if(!response.ok)throw new Error('Synchronisierungsstatus nicht verfügbar.');
  return await response.json() as {pending:number;errors:number};
}
export function segmentCalendarLabel(status?:string,error?:string):string{
  switch(status){
    case 'synced':return 'Outlook: synchronisiert';
    case 'pending':case 'syncing':return 'Outlook: Synchronisierung ausstehend';
    case 'error':return 'Outlook: '+(error||'Synchronisierung fehlgeschlagen');
    default:return 'Outlook: noch nicht synchronisiert';
  }
}


export type OutlookAppointmentDraft={
  transactionId:string;subject:string;start:string;end:string;isAllDay:boolean;
  location:string;description:string;showAs:string;reminderMinutes:number|null;
  requiredAttendees:string[];optionalAttendees:string[];teamsMeeting:boolean;
};
export class AppointmentError extends Error {
  constructor(message:string,public uncertain=false){super(message);}
}
export async function createOutlookAppointment(draft:OutlookAppointmentDraft):Promise<{id:string}>{
  const csrf=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store'});
  if(!csrf.ok)throw new Error('Sicherheitstoken nicht verfügbar.');
  const {token}=await csrf.json() as {token:string};
  let response:Response;
  try{
    response=await fetch('/api/v1/graph/calendar/events',{method:'POST',credentials:'same-origin',
      headers:{'X-CSRF-TOKEN':token,'Content-Type':'application/json'},body:JSON.stringify(draft)});
  }catch{
    throw new AppointmentError('Terminstatus unklar. Bitte zuerst Outlook prüfen.',true);
  }
  const data=await response.json().catch(()=>({})) as {id?:string;error?:string;code?:string};
  if(!response.ok)throw new AppointmentError(data.error||'Outlook-Termin konnte nicht erstellt werden (HTTP '+response.status+').',
    data.code==='event-uncertain'||response.status>=500);
  if(!data.id)throw new AppointmentError('Outlook-Erstellung nicht eindeutig bestätigt. Bitte Kalender prüfen.',true);
  return {id:data.id};
}
export function safeOutlookLink(value:string|null):string|null{
  if(!value)return null;
  try{const u=new URL(value);return u.protocol==='https:'&&u.port===''&&!u.username&&!u.password&&
    ['outlook.office.com','outlook.office365.com','outlook.live.com','outlook.cloud.microsoft'].includes(u.hostname)?u.href:null;}
  catch{return null;}
}

export type OutlookPerson={name:string;email:string};
export type OutlookSchedule={email:string;slots:string|null;organizer?:boolean};
async function schedulingPost<T>(route:string,body:unknown,signal:AbortSignal):Promise<T>{
  const csrf=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store',signal});
  if(!csrf.ok)throw new Error('Sicherheitstoken nicht verfügbar.');
  const {token}=await csrf.json() as {token:string};
  const response=await fetch('/api/v1/graph/calendar/'+route,{method:'POST',credentials:'same-origin',cache:'no-store',signal,
    headers:{'X-CSRF-TOKEN':token,'Content-Type':'application/json'},body:JSON.stringify(body)});
  const data=await response.json().catch(()=>null);
  if(!response.ok)throw new Error(data?.error||'Outlook-Planungsdaten nicht verfügbar.');
  return data as T;
}
export function searchOutlookPeople(query:string,signal:AbortSignal){
  return schedulingPost<OutlookPerson[]>('people',{query},signal);
}
export function readOutlookAvailability(addresses:string[],start:Date,end:Date,signal:AbortSignal,includeOrganizer=false){
  return schedulingPost<OutlookSchedule[]>('availability',{addresses,start:start.toISOString(),end:end.toISOString(),includeOrganizer},signal);
}
