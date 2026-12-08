import {describe,expect,it} from 'vitest';
import {filterClassicSettings,parseClassicFile} from './classicImportApi';

describe('Classic original file import',()=>{
  it('accepts UTF-8 BOM and sends only allowed scalar settings',()=>{
    const raw='\uFEFF'+JSON.stringify({
      ClientInstanceId:'test-source',ReminderLeadMinutes:7,
      ShowWeekendInWeekView:true,TicketSystemPassword:'do-not-send',
      TicketSystemPasswordEncrypted:'do-not-send',AiApiKeyEncrypted:'do-not-send',
      WebShortcuts:[{PasswordEncrypted:'do-not-send'}],NotifyOnTicketChanges:{secret:'do-not-send'}
    });
    const filtered=filterClassicSettings(raw);
    expect(filtered).toEqual({ClientInstanceId:'test-source',ReminderLeadMinutes:7,ShowWeekendInWeekView:true});
    expect(JSON.stringify(filtered)).not.toContain('do-not-send');
  });
  it('rejects invalid settings and retains prior export support',()=>{
    expect(()=>filterClassicSettings('[]')).toThrow();
    expect(()=>filterClassicSettings('{')).toThrow();
    expect(parseClassicFile(JSON.stringify({formatVersion:2,schemaVersion:32,sourceId:'old-source',
      tasks:[],segments:[],timeEntries:[],dayMarkers:[]})).sourceId).toBe('old-source');
  });
});
