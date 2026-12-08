export type ClassicImport = {
  formatVersion: number;
  sourceId: string;
  schemaVersion: number;
  tasks: unknown[];
  segments: unknown[];
  timeEntries: unknown[];
  dayMarkers: unknown[];
  settings?: { reminderLeadMinutes: number | null };
  warnings?: string[];
  taskMetadata?: unknown[];
  ticketBookings?: unknown[];
  monthlyAdjustments?: unknown[];
  legacySettings?: Record<string, boolean | number | string | null>;
};
export type ImportPreview = {
  taskCount: number; segmentCount: number; timeCount: number; markerCount: number;
  newTasks: number; newSegments: number; newTimeEntries: number; newMarkers: number;
  skippedExistingOrDuplicateMarkers: number;
  reminderLeadMinutes: number | null;
  warnings: string[];
  note: string;
  metadataCount: number; bookingCount: number; monthlyCount: number;
  newMetadata: number; newBookings: number; newMonthly: number;
  legacySettings?: Record<string, boolean | number | string | null>;
};
export type ImportBatch = {
  id: string; sourceId: string; createdAt: string;
  rowCount: number; importedLeadMinutes: number | null;
};
export type ImportResult = { batchId: string; inserted: number; skipped: number;
  reminderLeadMinutes: number | null };

async function withCsrf(path: string, method: 'POST' | 'DELETE', body?: ClassicImport) {
  const tokenReply = await fetch('/api/v1/auth/csrf', { credentials: 'same-origin', cache: 'no-store' });
  if (!tokenReply.ok) throw new Error('Sicherheitstoken konnte nicht geladen werden.');
  const { token } = await tokenReply.json() as { token: string };
  const response = await fetch(path, {
    method, credentials: 'same-origin',
    headers: { 'X-CSRF-TOKEN': token, ...(body ? { 'Content-Type': 'application/json' } : {}) },
    ...(body ? { body: JSON.stringify(body) } : {}),
  });
  if (!response.ok) {
    const message = await response.json().catch(() => ({})) as { error?: string };
    throw new Error(message.error || 'Import konnte nicht verarbeitet werden.');
  }
  if (response.status === 204) return null;
  return await response.json() as unknown;
}

// Read the original settings file locally and send only compatible fields.
const safeClassicSettings=['ClientInstanceId','ReminderLeadMinutes','ShowWeekendInWeekView',
  'HidePastTodayItems','NotificationSoundEnabled','NotifyOnNewAssignedTickets',
  'NotifyOnTicketChanges','DefaultSegmentDurationMinutes','CalendarTimeZoneId'] as const;
export function filterClassicSettings(raw:string):Record<string,unknown>{
  let value:unknown;
  try{value=JSON.parse(raw.replace(/^\uFEFF/,''));}
  catch{throw new Error('settings.json ist keine gültige JSON-Datei.');}
  if(!value||typeof value!=='object'||Array.isArray(value))
    throw new Error('settings.json muss ein JSON-Objekt enthalten.');
  const source=value as Record<string,unknown>;
  return Object.fromEntries(safeClassicSettings.filter(key=>
    Object.prototype.hasOwnProperty.call(source,key)&&
    ['string','number','boolean'].includes(typeof source[key])).map(key=>[key,source[key]]));
}
export async function convertClassicFiles(database:File,settings:File):Promise<ClassicImport>{
  if(database.size>48*1024*1024||settings.size>1024*1024)
    throw new Error('Maximal 48 MiB für die Datenbank und 1 MiB für settings.json.');
  const safeSettings=filterClassicSettings(await settings.text());
  const tokenReply=await fetch('/api/v1/auth/csrf',{credentials:'same-origin',cache:'no-store'});
  if(!tokenReply.ok)throw new Error('Sicherheitstoken konnte nicht geladen werden.');
  const {token}=await tokenReply.json() as {token:string};
  const form=new FormData();
  form.append('database',database,'TaskTool.db');
  form.append('settings',new Blob([JSON.stringify(safeSettings)],{type:'application/json'}),'settings.json');
  const response=await fetch('/api/v1/classic-import/convert',{method:'POST',
    credentials:'same-origin',cache:'no-store',headers:{'X-CSRF-TOKEN':token},body:form});
  if(!response.ok){
    const details=await response.json().catch(()=>({})) as {error?:string};
    throw new Error(details.error||(response.status===413?'Dateien zu groß (auch äußeren Reverse Proxy prüfen).':'Classic-Dateien konnten nicht gelesen werden (HTTP '+response.status+').'));
  }
  return parseClassicFile(await response.text());
}
export async function previewClassicImport(document: ClassicImport): Promise<ImportPreview> {
  return await withCsrf('/api/v1/classic-import/preview', 'POST', document) as ImportPreview;
}
export async function commitClassicImport(document: ClassicImport): Promise<ImportResult> {
  return await withCsrf('/api/v1/classic-import/commit', 'POST', document) as ImportResult;
}
export async function listClassicImports(): Promise<ImportBatch[]> {
  const response = await fetch('/api/v1/classic-import/batches', { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error('Importverlauf konnte nicht geladen werden.');
  return await response.json() as ImportBatch[];
}
export async function undoClassicImport(id: string): Promise<void> {
  await withCsrf('/api/v1/classic-import/batches/' + encodeURIComponent(id), 'DELETE');
}
export function parseClassicFile(content: string): ClassicImport {
  let data: unknown;
  try { data = JSON.parse(content); }
  catch { throw new Error('Ungültige Importdatei. Bitte die Classic-Originaldateien oder einen gültigen Export auswählen.'); }
  if (!data || typeof data !== 'object') throw new Error('Ungültige Importdatei.');
  const doc = data as Partial<ClassicImport>;
  if (![1, 2].includes(doc.formatVersion ?? -1) || !doc.sourceId ||
      !Array.isArray(doc.tasks) || !Array.isArray(doc.segments) ||
      !Array.isArray(doc.timeEntries) || !Array.isArray(doc.dayMarkers))
    throw new Error('Unbekanntes Importformat. Bitte TaskTool.db und settings.json auswählen.');
  return doc as ClassicImport;
}

export type ClassicArchiveOverview = {
  metadataCount: number; bookingCount: number; monthlyCount: number;
  settingsBatches: number;
};
export type ClassicTaskArchive = {
  metadata: null | {
    ticketUrl?: string; isPinned?: boolean; isZnunyAssigned?: boolean;
    isPlenaroShared?: boolean; ticketState?: string; ticketStateType?: string;
    ticketMinutesBooked?: number; ticketSecondsBooked?: number;
    outlookEntryId?: string;
  };
  ticketBookings: Array<{
    legacyId: string; ticketNumber: string; status: string; bookedMinutes: number;
    bookedAtUtc: string; shortDescription?: string; note?: string;
  }>;
};
async function readArchive<T>(path: string): Promise<T> {
  const response = await fetch(path, { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error('Classic-Archiv konnte nicht geladen werden.');
  return await response.json() as T;
}
export const readArchiveOverview = () => readArchive<ClassicArchiveOverview>('/api/v1/classic-import/archive/overview');
export const readTaskArchive = (id: string) =>
  readArchive<ClassicTaskArchive>('/api/v1/classic-import/archive/tasks/' + encodeURIComponent(id));
export const readImportedSettings = (batchId: string) =>
  readArchive<Record<string, unknown>>('/api/v1/classic-import/archive/settings/' + encodeURIComponent(batchId));

export type ClassicMonthlyAdjustment = {
  month: string; seconds: number; note: string; createdAt: string;
};
export const readClassicMonthly = () =>
  readArchive<ClassicMonthlyAdjustment[]>('/api/v1/classic-import/archive/monthly');
