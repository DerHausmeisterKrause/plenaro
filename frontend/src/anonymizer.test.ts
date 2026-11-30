import {describe,expect,it} from 'vitest';
import {LocalAnonymizer} from './anonymizer';
describe('local reversible pseudonyms',()=>{
  it('round trips names, mail, domain, repeated IPv4 and IPv6 and literal terms',()=>{
    const engine=new LocalAnonymizer();
    const text='Max Mustermann: max@example.org https://example.org/login 10.28.11.23:443 10.28.11.23 2001:db8:1234::42 Projekt Alpha';
    const masked=engine.anonymize(text,['Projekt Alpha']);
    for(const value of ['Max Mustermann','max@example.org','example.org','10.28.11.23','2001:db8:1234::42','Projekt Alpha'])expect(masked).not.toContain(value);
    expect(masked.match(/192\.0\.2\.1/g)).toHaveLength(2);
    expect(engine.restore(masked)).toBe(text);
    expect(engine.anonymize(text,['Projekt Alpha'])).toBe(masked);
    expect(engine.anonymize(masked,[])).toBe(masked);
    expect(engine.entries.find(x=>x.kind==='email')?.alias).toContain(engine.entries.find(x=>x.kind==='domain')?.alias);
  });
  it('masks the full name after a title and IPv6 with trailing punctuation',()=>{
    const engine=new LocalAnonymizer();
    const text='Herr Max Mustermann, Frau Anna Müller; fe80::1%eth0.';
    const masked=engine.anonymize(text,[]);
    expect(masked).not.toContain('Mustermann');expect(masked).not.toContain('Müller');
    expect(masked).not.toContain('eth0');
    expect(engine.restore(masked)).toBe(text);
  });
  it('preserves distinct literal spelling and does not interpret regex syntax',()=>{
    const engine=new LocalAnonymizer();
    const text='ACME acme ACME2 a+b aab';
    const masked=engine.anonymize(text,['ACME','a+b'],false);
    expect(masked).toContain('ACME2');expect(masked).toContain('aab');
    expect(engine.restore(masked)).toBe(text);
  });
  it('uses reserved IPv4 aliases and avoids addresses already present in input',()=>{
    const engine=new LocalAnonymizer();
    const text='10.0.0.1 192.0.2.1 10.0.0.1';
    const masked=engine.anonymize(text,[],false);
    expect(masked).not.toContain('192.0.2.1');
    expect(engine.restore(masked)).toBe(text);
    engine.clear();expect(engine.restore(masked)).toBe(masked);
  });
  it('only replaces recognized aliases in an edited KI response',()=>{
    const engine=new LocalAnonymizer();
    const alias=engine.anonymize('10.0.0.1',[],false);
    expect(engine.restore('ping '+alias+'; '+alias+'0')).toBe('ping 10.0.0.1; '+alias+'0');
  });
});
