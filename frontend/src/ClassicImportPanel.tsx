import { useEffect, useState, type ChangeEvent } from 'react';
import { DatabaseBackup, FileJson2, RotateCcw, Upload } from 'lucide-react';
import { ClassicArchiveOverviewPanel, ClassicImportedSettings } from './ClassicArchivePanels';
import {
  commitClassicImport, listClassicImports, parseClassicFile, previewClassicImport, convertClassicFiles,
  undoClassicImport, type ClassicImport, type ImportBatch, type ImportPreview,
} from './classicImportApi';

export function ClassicImportPanel() {
  const [database,setDatabase]=useState<File|null>(null);
  const [settings,setSettings]=useState<File|null>(null);
  const [document, setDocument] = useState<ClassicImport | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [batches, setBatches] = useState<ImportBatch[]>([]);
  const [refreshVersion, setRefreshVersion] = useState(0);
  const [settingsBatch, setSettingsBatch] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  async function refreshBatches() {
    try { setBatches(await listClassicImports()); setRefreshVersion(value => value + 1); }
    catch (e) { setError(e instanceof Error ? e.message : 'Importverlauf nicht verfügbar.'); }
  }
  useEffect(() => { void refreshBatches(); }, []);

  async function chooseFile(event: ChangeEvent<HTMLInputElement>) {
    setDocument(null); setPreview(null); setError(''); setNotice('');
    const file = event.target.files?.[0];
    if (!file) return;
    if (file.size > 12 * 1024 * 1024) {
      setError('Importdatei ist größer als 12 MiB.'); return;
    }
    setBusy(true);
    try {
      const parsed = parseClassicFile(await file.text());
      const result = await previewClassicImport(parsed);
      setDocument(parsed); setPreview(result);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Importvorschau fehlgeschlagen.');
    } finally { setBusy(false); }
  }

  function selectRaw(kind:'database'|'settings',event:ChangeEvent<HTMLInputElement>){
    const file=event.target.files?.[0]??null;
    if(kind==='database')setDatabase(file);else setSettings(file);
    setDocument(null);setPreview(null);setError('');setNotice('');
  }
  async function prepareRaw(){
    if(!database||!settings||busy)return;
    setBusy(true);setError('');setNotice('');setDocument(null);setPreview(null);
    try{
      const parsed=await convertClassicFiles(database,settings);
      const result=await previewClassicImport(parsed);
      setDocument(parsed);setPreview(result);
    }catch(e){setError(e instanceof Error?e.message:'Classic-Importvorschau fehlgeschlagen.');}
    finally{setBusy(false);}
  }

  async function commit() {
    if (!document || !preview || busy) return;
    if (!window.confirm('Altdaten jetzt für dein Benutzerkonto importieren? Bitte vorher PostgreSQL-Backup erstellen.')) return;
    setBusy(true); setError(''); setNotice('');
    try {
      const result = await commitClassicImport(document);
      setNotice(`Import abgeschlossen: ${result.inserted} neue Datensätze, ${result.skipped} bereits vorhanden oder übersprungen. Import-ID: ${result.batchId}`);
      setDocument(null); setPreview(null);
      await refreshBatches();
    } catch (e) { setError(e instanceof Error ? e.message : 'Import fehlgeschlagen.'); }
    finally { setBusy(false); }
  }

  async function rollback(id: string) {
    if (busy || !window.confirm('Diesen Import rückgängig machen? Plenaro bricht ab, falls importierte Daten inzwischen bearbeitet wurden oder abhängige Daten existieren.')) return;
    setBusy(true); setError(''); setNotice('');
    try {
      await undoClassicImport(id);
      setNotice('Import wurde vollständig rückgängig gemacht.');
      await refreshBatches();
    } catch (e) { setError(e instanceof Error ? e.message : 'Rücknahme nicht möglich.'); }
    finally { setBusy(false); }
  }

  return <section className="content-card um-panel classic-import-panel" aria-label="Classic-Import">
    <div className="um-section-title"><DatabaseBackup size={20}/><h2>Desktop-Daten importieren</h2></div>
    <p>Übernimm Aufgaben, Zeitsegmente, abgeschlossene Aufgaben-Zeitbuchungen und Tagesmarker
      aus der SQLite-Datenbank von Plenaro Classic. Alte Ticketbuchungen, Monatskorrekturen und
      Zusatzfelder landen getrennt in einem nur lesbaren Archiv. Nur für dein Benutzerkonto.</p>
    <p className="um-hint">Classic zuerst vollständig schließen, damit alle SQLite-Änderungen gespeichert sind.
      Wähle die beiden Originaldateien aus dem Classic-Verzeichnis. Plenaro liest settings.json lokal
      und überträgt nur freigegebene Einstellungen. Die Datenbank wird auf dem eigenen Server
      automatisch konvertiert; es folgt eine Vorschau. Zugangsdaten müssen neu eingegeben werden.</p>
    <label className="classic-import-upload"><DatabaseBackup size={16}/>TaskTool.db auswählen
      <input type="file" accept=".db,.sqlite,.sqlite3" disabled={busy} onChange={e=>selectRaw('database',e)}/>
    </label>
    <label className="classic-import-upload"><FileJson2 size={16}/>settings.json auswählen
      <input type="file" accept=".json,application/json" disabled={busy} onChange={e=>selectRaw('settings',e)}/>
    </label>
    <button type="button" className="button button-primary" disabled={busy||!database||!settings}
      onClick={()=>void prepareRaw()}>Dateien prüfen und Importvorschau anzeigen</button>
    <details><summary>Alternativ bereits konvertierte Importdatei verwenden</summary>
      <label className="classic-import-upload"><FileJson2 size={16}/>Bereinigte Importdatei auswählen
        <input type="file" accept=".json,application/json" disabled={busy} onChange={e => void chooseFile(e)}/>
      </label>
    </details>
    {busy && <p role="status">Importdaten werden geprüft oder verarbeitet …</p>}
    {error && <p role="alert" className="um-feedback failure">{error}</p>}
    {notice && <p role="status" className="um-feedback success">{notice}</p>}
    {preview && <>
      <h3>Importvorschau · Desktop-Schema v{document?.schemaVersion}</h3>
      <div className="classic-import-summary">
        <span>Aufgaben <strong>{preview.newTasks} / {preview.taskCount}</strong></span>
        <span>Zeitsegmente <strong>{preview.newSegments} / {preview.segmentCount}</strong></span>
        <span>Zeitbuchungen <strong>{preview.newTimeEntries} / {preview.timeCount}</strong></span>
        <span>Tagesmarker <strong>{preview.newMarkers} / {preview.markerCount}</strong></span>
        {(preview.metadataCount ?? 0) > 0 && <span>Classic-Feldinformationen <strong>{preview.newMetadata} / {preview.metadataCount}</strong></span>}
        {(preview.bookingCount ?? 0) > 0 && <span>Historische Ticketbuchungen <strong>{preview.newBookings} / {preview.bookingCount}</strong></span>}
        {(preview.monthlyCount ?? 0) > 0 && <span>Alte Monatskorrekturen <strong>{preview.newMonthly} / {preview.monthlyCount}</strong></span>}
      </div>
      <p className="um-hint">Jeweils: neu / im Export. Bereits importierte Einträge werden nicht doppelt angelegt.
        Bestehende Webdaten werden nicht überschrieben.</p>
      <p>{preview.reminderLeadMinutes !== null
        ? `Erinnerungsvorlauf aus Classic: ${preview.reminderLeadMinutes} Minuten (wird übernommen).`
        : 'Keine kompatible Reminder-Einstellung enthalten.'}</p>
      <p className="um-hint">Die Vorschau ist noch keine Buchung. Bei Konflikten wird der gesamte Import zurückgerollt.</p>
      {preview.warnings.length > 0 && <details className="classic-import-warnings">
        <summary>{preview.warnings.length} Importhinweise anzeigen</summary>
        <ul>{preview.warnings.slice(0, 50).map((message, i) => <li key={i}>{message}</li>)}</ul>
      </details>}
      <button type="button" className="button button-primary" disabled={busy} onClick={() => void commit()}>
        <Upload size={16}/>Import ausführen
      </button>
    </>}
    <ClassicArchiveOverviewPanel refreshVersion={refreshVersion}/>
    <h3>Importverlauf und sichere Rücknahme</h3>
    {batches.length === 0 ? <p className="um-hint">Noch kein Import ausgeführt.</p> :
      <div className="classic-import-batches">{batches.map(batch =>
        <div className="classic-import-batch" key={batch.id}>
          <span><strong>{new Intl.DateTimeFormat('de-DE',{dateStyle:'short',timeStyle:'short'}).format(new Date(batch.createdAt))}</strong>
            <small>{batch.rowCount} Datensätze · Quelle: {batch.sourceId}</small></span>
          <div className="classic-archive-batch-actions">
            <button className="button button-secondary" type="button"
              onClick={() => setSettingsBatch(current => current === batch.id ? null : batch.id)}>
              {settingsBatch === batch.id ? 'Einstellungen schließen' : 'Archivierte Einstellungen'}
            </button>
            <button className="button button-secondary" type="button" disabled={busy}
              onClick={() => void rollback(batch.id)}><RotateCcw size={14}/>Rückgängig</button>
          </div>
          {settingsBatch === batch.id && <ClassicImportedSettings batchId={batch.id}/>} 
        </div>)}</div>}
    <p className="um-hint">Rücknahme ist nur möglich, wenn die importierten Datensätze unverändert sind und keine
      weiteren Zeitdaten an diesen Aufgaben hängen. Vor dem Import zusätzlich eine Datenbanksicherung erstellen.</p>
    <p className="um-hint">Nicht aktiv übertragen werden: Ticketaktionen/-synchronisation,
      Outlook-Verknüpfungen, Wiki-Caches, Zugangsdaten, offene Timer und
      Anwesenheits-/Pausenzeiten. Alte Ticketbuchungen, Aufgabenfelder und Monatskorrekturen
      bleiben ausdrücklich im nur lesbaren Archiv und werden nicht erneut abgerechnet.</p>
  </section>;
}
