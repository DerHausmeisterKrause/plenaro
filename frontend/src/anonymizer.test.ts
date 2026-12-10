import {describe,expect,it} from 'vitest';
import {LocalAnonymizer} from './anonymizer';
import {addressNumber,networkBase} from './anonymizerNetwork';
describe('local reversible pseudonyms',()=>{
  it('round trips names, mail, domain, repeated IPv4 and IPv6 and literal terms',()=>{
    const engine=new LocalAnonymizer();
    const text='Max Mustermann: max@example.org https://example.org/login 198.51.100.23:443 198.51.100.23 2001:db8:1234::42 Projekt Alpha';
    const masked=engine.anonymize(text,['Projekt Alpha']);
    for(const value of ['Max Mustermann','max@example.org','example.org','198.51.100.23','2001:db8:1234::42','Projekt Alpha'])expect(masked).not.toContain(value);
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

describe('extended sensitive data detection',()=>{
  it('preserves syntax in ENV, JSON, YAML, XML, command flags, INI and log headers',()=>{
    const e=new LocalAnonymizer();
    const lines=[
      'PASSWORD=TestPassword123!', 'API_KEY=test_api_123456789','JOIN_TOKEN=test_token_abcdef123456',
      'CLIENT_SECRET=test_secret_987654321','Authorization: Bearer test_token_xyz123',
      'password: "TestPassword123!"','{"password": "TestPassword123!", "port":443}',
      '--password TestPassword123!','<passwd>xml-password-123</passwd>',
      'api-key: another key value','SESSION_ID=session-abcdef','Cookie: sid=session-abcdef; auth=cookie-1234',
      'Set-Cookie: auth=cookie-1234; Path=/; HttpOnly; Secure','PSK=psk-secret-value',
      'snmp-server community snmp-private RO','REFRESH_TOKEN=refresh-123456',
      'PWD=caseSecret','PWD=CASESECRET','raw TestPassword123! repeated',
      'Server=db.example.org;User ID=adminuser;Password=secret with spaces;Port=5432;',
      'postgresql://dbadmin:db%40secret@db.example.org:5432/db?sig=signing-secret&limit=5',
    ];
    const source=lines.join('\r\n'),masked=e.anonymize(source,[],false);
    for(const value of ['TestPassword123!','test_api_123456789','test_token_abcdef123456','test_secret_987654321',
      'test_token_xyz123','xml-password-123','another key value','session-abcdef','cookie-1234','psk-secret-value',
      'snmp-private','refresh-123456','caseSecret','CASESECRET','adminuser','secret with spaces','dbadmin','db%40secret','signing-secret'])
      expect(masked).not.toContain(value);
    expect(masked).toContain('Authorization: Bearer ');expect(masked).toContain('{"password": "');
    expect(masked).toContain('", "port":443}');expect(masked).toContain('Path=/; HttpOnly; Secure');
    expect(masked).toContain(':5432/db?sig=');expect(masked).toContain('&limit=5');
    expect(masked.split('\r\n')).toHaveLength(lines.length);
    expect(e.entries.filter(x=>x.original.toLowerCase()==='casesecret')).toHaveLength(2);
    expect(e.restore(masked)).toBe(source);
    expect(e.anonymize(masked,[],false)).toBe(masked);
  });
  it('masks PEM, escaped PEM and multiline YAML without losing formatting',()=>{
    const e=new LocalAnonymizer();
    // Deliberately fake body, assemble the PEM marker at runtime.
    const begin='-----BEGIN '+'OPENSSH PRIVATE KEY-----';
    const plainBegin='-----BEGIN '+'PRIVATE KEY-----';
    const source=begin+'\r\nABCDEFGHIJK123456\r\nZYXWVUTSRQ987654\r\n-----END OPENSSH PRIVATE KEY-----\r\nsecret: |\r\n  multiline-first-secret\r\n  multiline-second-secret\r\nport: 443\r\n{"key":"'+plainBegin+'\\nencoded-body-123\\n-----END PRIVATE KEY-----"}';
    const masked=e.anonymize(source,[],false);
    for(const value of ['ABCDEFGHIJK123456','ZYXWVUTSRQ987654','multiline-first-secret','multiline-second-secret','encoded-body-123'])expect(masked).not.toContain(value);
    expect(masked).toContain(begin+'\r\n');
    expect(masked).toContain('secret: |\r\n  ');expect(masked).toContain('port: 443');
    expect(e.restore(masked)).toBe(source);
  });
  it('normalizes spelling and maintains exact original occurrence sequence',()=>{
    const e=new LocalAnonymizer();
    const source='ACME acme Acme AcMe\nEXAMPLE.org example.ORG\nA@EXAMPLE.org a@example.org\nFD00:0:0:0:0:0:0:1 fd00::1\n00:1A:2B:3C:4D:5E 00-1a-2b-3c-4d-5e 001A.2B3C.4D5E\nMAC: 001A2B3C4D5E\nMax Müller max müller MAX MÜLLER';
    const masked=e.anonymize(source,['ACME']);
    expect(new Set(masked.split('\n')[0].split(' ')).size).toBe(1);
    expect(new Set(masked.split('\n')[1].split(' ')).size).toBe(1);
    expect(new Set(masked.split('\n')[2].split(' ')).size).toBe(1);
    expect(new Set(masked.split('\n')[3].split(' ')).size).toBe(1);
    const mac=masked.split('\n')[4].split(' ');
    expect(new Set(mac).size).toBe(1);expect(mac[0]).toMatch(/^02(?::[0-9a-f]{2}){5}$/);
    expect(masked.split('\n')[5]).toBe('MAC: '+mac[0]);
    expect(new Set(masked.split('\n')[6].split(' ')).size).toBe(1);
    expect(e.restore(masked)).toBe(source);
    expect(e.ambiguousRestorations).toBe(0);
    const edited='KI: '+masked.split('\n')[0].split(' ')[0];
    expect(e.restore(edited)).toBe('KI: ACME');
    expect(e.ambiguousRestorations).toBeGreaterThan(0);
  });
  it('handles national/international phones and preserves technical diagnostics',()=>{
    const e=new LocalAnonymizer();
    const numbers=['+49 30 12345678','0049 30 12345678','030 12345678','08031 / 123456',
      '08031-123456','+49 (0) 8031 123456','+49 171 1234567','0171 1234567','Tel.: 08031 123456',
      '+44 20 7946 0958','+1 202 555 0123'];
    const technical='2026-12-10 08:30:01 HTTP 503 port 443 version 7.3.8 version 1.2.3.4\nDie Anmeldung\nDer Fehler\nAnwendung Plenaro\nGraylog Nginx Postfix MongoDB Teleport Confluence Znuny Docker Kubernetes LDAP SMTP HTTP HTTPS\nfile.log 001A2B3C4D5E';
    const source=numbers.join('\n')+'\n'+technical,masked=e.anonymize(source,[]);
    for(const num of numbers)expect(masked).not.toContain(num);
    expect(masked).toContain(technical);
    expect(e.counts.phone).toBe(numbers.length);
    expect(e.restore(masked)).toBe(source);
  });
  it('handles CIDR, identities, paths, LDAP, bank data, addresses and configurable IDs',()=>{
    const e=new LocalAnonymizer();
    const source=[
      'NET 198.18.0.0/16 fd00:abcd::/64','DOMAIN\\max',
      'C:\\Users\\max\\report.txt /home/max/report.log',
      '\\\\fileserver\\privateShare\\customerFolder\\file.txt',
      'CN=Max Müller,OU=IT-Abteilung,DC=internal,DC=example',
      'Ticketnummer: 202612100001','Personalnummer: 123456','Kundennummer: K-987654',
      'Vertragsnummer: V-123456','IBAN: DE89 3704 0044 0532 0130 00',
      'BIC: COBADEFFXXX','Musterstraße 12, 12345 Musterstadt'
    ].join('\n');
    const masked=e.anonymize(source,[],{ticket:true,personnel:true,customer:true,contract:true});
    for(const value of ['198.18.0.0','fd00:abcd','DOMAIN\\max','Users\\max','/home/max/','fileserver',
      'privateShare','customerFolder','Max Müller','IT-Abteilung','DC=internal','202612100001','123456','K-987654',
      'V-123456','DE89 3704','COBADEFFXXX','Musterstraße 12','12345 Musterstadt'])expect(masked).not.toContain(value);
    expect(masked).toContain('/16');expect(masked).toContain('/64');expect(masked).toContain('CN=');expect(masked).toContain(',OU=');
    expect(e.restore(masked)).toBe(source);
    expect(new LocalAnonymizer().anonymize('Ticketnummer: 202612100001',[])).toBe('Ticketnummer: 202612100001');
  });
  it('prioritizes secrets and explicit terms over name, domain and IP overlaps',()=>{
    const e=new LocalAnonymizer();
    const source='PASSWORD=alpha@example.org\nTOKEN=198.51.100.23\nalpha@example.org\nMax Mustermann\nDie Anmeldung';
    const masked=e.anonymize(source,['Max Mustermann','Anmeldung']);
    expect(masked).not.toContain('alpha@example.org');expect(masked).not.toContain('198.51.100.23');
    expect(e.entries.find(x=>x.original==='Max Mustermann')?.kind).toBe('term');
    expect(e.entries.find(x=>x.original==='alpha@example.org')?.kind).toBe('password');
    expect(e.restore(masked)).toBe(source);
  });
  it('keeps state transactional on capacity error, handles a large log and respects switches',()=>{
    const e=new LocalAnonymizer();
    const log='2026-12-10 12:00:00 HTTP 503 host srv-db01 PASSWORD=some-secret-123 198.51.100.23\n'.repeat(2500);
    const masked=e.anonymize(log,[],false);
    expect(e.counts.password).toBe(2500);expect(e.counts.ipv4).toBe(2500);
    expect(masked).not.toContain('some-secret-123');expect(e.restore(masked)).toBe(log);
    const before=e.entries.length;
    expect(()=>e.anonymize('10.0.0.1 '.repeat(60000),[])).toThrow();
    expect(e.entries).toHaveLength(before);
    expect(new LocalAnonymizer().anonymize('PASSWORD=keep-secret',[],{password:false})).toBe('PASSWORD=keep-secret');
  });
});

describe('syntax and local security boundaries',()=>{
  it('counts multiple adjacent assignments separately without swallowing keys',()=>{
    const e=new LocalAnonymizer(),source='PASSWORD=secret123! PASSWORD=secret123!';
    const masked=e.anonymize(source,[],false);
    expect(masked.match(/PASSWORD=/g)).toHaveLength(2);
    expect(e.counts.password).toBe(2);
    expect(e.restore(masked)).toBe(source);
  });
  it('recognizes passwords inside quoted connection strings without consuming other properties',()=>{
    const e=new LocalAnonymizer();
    const source='{"connectionString":"Server=db.example.org;User ID=DbUser;Password=secret value;Port=5432","version":"2.0"}';
    const masked=e.anonymize(source,[],false);
    expect(masked).not.toContain('secret value');expect(masked).not.toContain('DbUser');
    expect(masked).toContain(';Port=5432","version":"2.0"}');
    expect(()=>JSON.parse(masked)).not.toThrow();
    expect(e.restore(masked)).toBe(source);
  });
});

describe('fail-closed secret verification and alternate formats',()=>{
  it('masks repeated embedded secrets and retains an exact round trip',()=>{
    const e=new LocalAnonymizer(),source='PASSWORD=key123456\nprefixkey123456suffix';
    const masked=e.anonymize(source,[],false);
    expect(masked).not.toContain('key123456');
    expect(e.restore(masked)).toBe(source);
    expect(e.anonymize(masked,[],false)).toBe(masked);
  });
  it('refuses output if a detected secret is also an immutable config key',()=>{
    const e=new LocalAnonymizer();
    expect(()=>e.anonymize('password=password',[],false)).toThrow(/Geheimwert/);
    expect(e.entries).toHaveLength(0);
  });
  it('masks opaque cookies, final connection password, trailing IPv4 punctuation and spaced user paths',()=>{
    const e=new LocalAnonymizer(),source=[
      'Cookie: opaque-cookie-value',
      '{"connectionString":"Server=db.example.org;Password=secret value"}',
      'IP 10.1.1.1.',
      'C:\\Users\\Max Beispiel\\file.txt',
      '"\\\\fileserver\\Private Share\\Folder Name\\report.txt"'
    ].join('\n');
    const masked=e.anonymize(source,[],false);
    for(const value of ['opaque-cookie-value','secret value','10.1.1.1','Max Beispiel','Private Share','Folder Name'])expect(masked).not.toContain(value);
    expect(e.restore(masked)).toBe(source);
  });
  it('prioritizes a global first name but removes the remaining surname',()=>{
    const e=new LocalAnonymizer(),source='Max Mustermann';
    const masked=e.anonymize(source,['Max']);
    expect(masked).not.toContain('Mustermann');
    expect(e.entries.find(x=>x.original==='Max')?.kind).toBe('term');
    expect(e.restore(masked)).toBe(source);
  });
  it('retains the original case sequence of recent unchanged batches',()=>{
    const e=new LocalAnonymizer(),a='ACME acme',b='Acme AcMe acme';
    const ma=e.anonymize(a,['ACME']),mb=e.anonymize(b,['ACME']);
    expect(e.restore(ma)).toBe(a);
    expect(e.restore(mb)).toBe(b);
  });
});

it('retains YAML quoted authorization and cookie delimiters and masks inline private-key bodies',()=>{
  const e=new LocalAnonymizer();
  const begin='-----BEGIN '+'PRIVATE KEY-----';
  const source='Authorization: "Bearer token-123456"\nCookie: "sid=cookie-123456; foo=another-cookie"\nprivateKey='+begin+'fake-key-body-123-----END PRIVATE KEY-----';
  const masked=e.anonymize(source,[],false);
  expect(masked).toContain('Authorization: "Bearer ');
  expect(masked).toContain('Cookie: "sid=');
  expect(masked).toContain('; foo=');
  expect(masked).toContain('privateKey='+begin);
  for(const value of ['token-123456','cookie-123456','another-cookie','fake-key-body-123'])expect(masked).not.toContain(value);
  expect(e.restore(masked)).toBe(source);
});

describe('central policy regression cases',()=>{
  it('masks full FQDN, bare host and dotted username consistently across contexts',()=>{
    const e=new LocalAnonymizer();
    const source=['host=server_01.example.org','https://server_01.example.org:443/api','ping server_01',
      'username=demo.user','demo.user','DOMAIN\\Demo.User','/home/demo.user/file.txt'].join('\n');
    const masked=e.anonymize(source,[],false);
    expect(masked).not.toContain('server_01');expect(masked).not.toContain('demo.user');
    expect(masked).toContain(':443/api');expect(e.entries.filter(x=>x.original.toLowerCase()==='demo.user')).toHaveLength(1);
    expect(e.entries.find(x=>x.original==='demo.user')?.kind).toBe('username');
    expect(e.restore(masked)).toBe(source);
  });
  it('groups configured variants including accents, abbreviations and literal pipes',()=>{
    const e=new LocalAnonymizer();
    const source='Beispielorganisation beispiel-organisation BO\nMüller Muller Mueller MÜLLER Mu\u0308ller\nA|B';
    const masked=e.anonymize(source,['Beispielorganisation | Beispiel-Organisation | BO','Müller | Mueller','A\\|B'],
      false,{groupTerms:true,accentInsensitive:true});
    const lines=masked.split('\n');
    expect(new Set(lines[0].split(' ')).size).toBe(1);
    expect(new Set(lines[1].split(' ')).size).toBe(1);
    expect(masked).not.toContain('A|B');expect(e.restore(masked)).toBe(source);
  });
  it('preserves HTTP error messages, versions and recognizes service desk identifier families',()=>{
    const e=new LocalAnonymizer();
    const technical='HTTP 502 Bad Gateway\nHTTP/1.1 503 Service Unavailable\nNginx 1.24.0 port 443\n2026-01-01 09:00:00';
    const ids='INC001234 REQ-123456 CHG000123 RITM001234 SCTASK000123 Ticket: 202601010001 Incident-ID: 43210';
    const masked=e.anonymize(technical+'\n'+ids,[],{ticket:true});
    expect(masked).toContain(technical);
    for(const id of ['INC001234','REQ-123456','CHG000123','RITM001234','SCTASK000123','202601010001','43210'])expect(masked).not.toContain(id);
    expect(e.restore(masked)).toBe(technical+'\n'+ids);
    expect(new LocalAnonymizer().anonymize(ids,[],false)).toBe(ids);
  });
  it('creates valid aligned networks and preserves membership and nested prefixes',()=>{
    const e=new LocalAnonymizer();
    const source='198.18.0.0/16 198.18.10.0/24 198.18.10.23 2001:db8:abcd::/48 2001:db8:abcd:1::/64 2001:db8:abcd:1::42';
    const masked=e.anonymize(source,[],false),parts=masked.split(' ');
    for(const [net,sub,host] of [parts.slice(0,3),parts.slice(3,6)]){
      const [address,prefix]=net.split('/'),[subAddress,subPrefix]=sub.split('/');
      const a=addressNumber(address),b=addressNumber(subAddress),c=addressNumber(host);
      expect(networkBase(a.number,a.bits,Number(prefix))).toBe(a.number);
      expect(networkBase(b.number,b.bits,Number(subPrefix))).toBe(b.number);
      expect(networkBase(b.number,a.bits,Number(prefix))).toBe(a.number);
      expect(networkBase(c.number,b.bits,Number(subPrefix))).toBe(b.number);
    }
    expect(parts[0]).toMatch(/\/16$/);expect(parts[3]).toMatch(/\/48$/);
    expect(e.restore(masked)).toBe(source);
    expect(e.anonymize(masked,[],false)).toBe(masked);
  });
  it('shares exact case-sensitive secret identity across formats, optionally discards originals',()=>{
    const source='PASSWORD=ExampleSecret123\nAPI_KEY=ExampleSecret123\n{"token":"ExampleSecret123"}\n<secret>examplesecret123</secret>\n198.51.100.23';
    const e=new LocalAnonymizer(),masked=e.anonymize(source,[],false,{reversibleSecrets:false});
    const aliases=masked.match(/X-[0-9a-f]+-\d+-Z/g)!;
    expect(aliases).toHaveLength(4);expect(new Set(aliases.slice(0,3)).size).toBe(1);
    expect(aliases[3]).not.toBe(aliases[0]);expect(JSON.stringify(e.entries)).not.toContain('ExampleSecret123');
    expect(e.restore(masked)).not.toContain('ExampleSecret123');
    expect(e.restore(masked)).toContain('198.51.100.23');
    expect(e.anonymize(masked,[],false,{reversibleSecrets:false})).toBe(masked);
    const reversible=new LocalAnonymizer(),m=reversible.anonymize(source,[],false);
    expect(new Set(m.match(/X-[0-9a-f]+-\d+-Z/g)!.slice(0,3)).size).toBe(1);
    expect(reversible.restore(m)).toBe(source);
  });
});

it('does not reclassify filenames after hyphenated Windows user aliases',()=>{
  const e=new LocalAnonymizer(),source='C:\\Users\\demo-user\\report.txt';
  const masked=e.anonymize(source,[],false);
  expect(masked).toContain('\\report.txt');
  expect(masked).not.toContain('demo-user');
  expect(e.anonymize(masked,[],false)).toBe(masked);
  expect(e.restore(masked)).toBe(source);
});
it('keeps HTTP errors but masks a real postal address elsewhere on the same line',()=>{
  const e=new LocalAnonymizer(),source='HTTP 502 Bad Gateway; Musterstraße 12';
  const masked=e.anonymize(source,[],false);
  expect(masked).toContain('HTTP 502 Bad Gateway;');
  expect(masked).not.toContain('Musterstraße 12');
  expect(e.restore(masked)).toBe(source);
});
