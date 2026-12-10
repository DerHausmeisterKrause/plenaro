// Local detection rules. No network, persistence or logging.
import {canonicalNetwork} from './anonymizerNetwork';
export const categoryLabels={
  password:'Passwörter',apiKey:'API-Schlüssel',token:'Tokens',secret:'Secrets',
  authorization:'Authorization / Basic / Bearer',session:'Session-IDs',cookie:'Cookies',
  privateKey:'Private Schlüssel',community:'SNMP Community',psk:'Pre-Shared Keys',
  query:'Sensible URL-Parameter',email:'E-Mail-Adressen',domain:'Domains / FQDNs',
  hostname:'Hostnamen',ipv4:'IPv4-Adressen',ipv6:'IPv6-Adressen',network:'CIDR-Netze',
  mac:'MAC-Adressen',phone:'Telefonnummern',username:'Benutzernamen',
  ldap:'LDAP-DNs',path:'UNC-Pfade',ticket:'Ticketnummern',personnel:'Personalnummern',
  customer:'Kundennummern',contract:'Vertragsnummern',iban:'IBAN',bic:'BIC',
  address:'Postanschriften',name:'Personennamen',term:'Hinterlegte Begriffe'
} as const;
export type Kind=keyof typeof categoryLabels;
export type Options=Partial<Record<Kind,boolean>>;
export const defaultOptions=Object.fromEntries(Object.keys(categoryLabels).map(k=>
  [k,!['ticket','personnel','customer','contract'].includes(k)])) as Record<Kind,boolean>;
export const secretKinds=new Set<Kind>(['password','apiKey','token','secret','authorization',
  'session','cookie','privateKey','community','psk','query']);
export type Span={start:number;end:number;value:string;kind:Kind;priority:number;canonical?:string};
export type DetectionSettings={accentInsensitive?:boolean;groupTerms?:boolean;additionalTerms?:string[];reversibleSecrets?:boolean};
export const escapeRegex=(v:string)=>v.replace(/[.*+?^$(){}|[\]\\]/g,'\\$&');
const fold=(s:string)=>s.normalize('NFKC').toLowerCase();
export function valid4(s:string){return /^(?:\d{1,3}\.){3}\d{1,3}$/.test(s)&&s.split('.').every(n=>Number(n)<=255);}
export function canonical6(s:string):string|null{
  try{
    const [address,zone,...extra]=s.split('%');
    if(extra.length||!address.includes(':')||(zone!==undefined&&!zone))return null;
    const host=new URL('http://['+address+']/').hostname;
    return host.startsWith('[')?host.slice(1,-1)+(zone?'%'+zone.toLowerCase():''):null;
  }catch{return null;}
}
export function normalize(kind:Kind,value:string):string{
  if(secretKinds.has(kind))return value;
  if(kind==='mac')return value.replace(/[:.-]/g,'').toLowerCase();
  if(kind==='ipv4')return value.split('.').map(Number).join('.');
  if(kind==='ipv6')return canonical6(value)??fold(value);
  if(kind==='network'){
    return canonicalNetwork(value);
  }
  if(kind==='phone'){
    const raw=value.replace(/\(0\)/g,'').replace(/[^\d+]/g,'');
    return raw.startsWith('00')?'+'+raw.slice(2):raw.startsWith('0')?'+49'+raw.slice(1):raw;
  }
  if(kind==='iban'||kind==='bic')return fold(value).replace(/\s/g,'');
  if(kind==='domain'||kind==='hostname')return fold(value).replace(/\.$/,'');
  return fold(value).replace(/[ \t]+/g,' ');
}
const technical=new Set(('graylog nginx postfix mongodb teleport confluence znuny docker kubernetes ldap smtp http https ssh tls ssl tcp udp dns dhcp snmp api json yaml xml ini linux windows debian ubuntu apache redis postgres postgresql microsoft outlook teams plenaro grafana elasticsearch opnsense proxmox ansible git github error warning info debug trace loading').split(' '));
const nouns=new Set(('die der das den dem des ein eine einer einem einen kein keine dieser diese dieses hier dort heute morgen gestern anmeldung fehler anwendung verbindung server dienst system benutzer kunde mitarbeiter kontakt ticket auftrag kostenstelle status nachricht antwort notiz hinweis problem datei ordner zugriff passwort token secret adresse nummer name vorname nachname projekt installation update konfiguration fehlermeldung fehlgeschlagen erfolgreich neue neuer neues technische technischer technisches interner interne ip port version start ende zeit datum uhr gruppe rolle team support leitung abteilung geschäftsführung unternehmen gmbh ag test beispiel sicherheit verbindungsfehler').split(' '));
const firstNames=new Set(('max maximilian anna anne maria marie johann johannes hans peter paul klaus michael thomas martin stefan stephan andreas christian christoph markus marcus marcel daniel david alex alexander sandra sabine julia juliane sophie sophia emma laura lena lisa sarah sara nathalie natalie monika susanne nicole katharina katrin elisabeth eva jana jens frank holger bernd wolfgang jürgen juergen günter guenter franz josef joseph georg robert richard patrick philipp felix lucas lukas leon tim tom tobias sebastian matthias simon marco mario florian oliver andrea alice bob john jane james mary william emily olivia amir ahmed ali mohammed mehmet ayse ayşe fatima jean pierre luca giulia antonio carlos juan sofia').split(' '));
const label='[\\p{L}\\p{N}_](?:[\\p{L}\\p{N}_-]{0,61}[\\p{L}\\p{N}_])?';
const domainPattern='(?:'+label+'\\.)+[\\p{L}][\\p{L}\\p{N}_-]{0,62}';
const namePart="[\\p{L}][\\p{L}\\p{M}]{1,40}(?:[-’'][\\p{L}][\\p{L}\\p{M}]{1,40})*";
const titlePart="[\\p{Lu}][\\p{Ll}\\p{M}]{1,40}(?:[-’'][\\p{Lu}][\\p{Ll}\\p{M}]{1,40})*";
const fileSuffix=new Set('log txt json yaml yml xml ini conf cfg sh ps1 py js ts tsx css html htm php pl exe dll so deb rpm tar gz zip pdf doc docx xlsx csv db sqlite sqlite3 cer crt pem key pfx p12 md bak service socket localtime'.split(' '));
function keyKind(raw:string):Kind|null{
  const k=raw.toLowerCase().replace(/[-_. ]/g,'');
  if(/(?:privatekey|sshprivatekey|tlsprivatekey)$/.test(k))return 'privateKey';
  if(/(?:password|passwd|pwd|passphrase)$/.test(k))return 'password';
  if(/(?:apikey|accesskey|subscriptionkey|privatekeyid)$/.test(k))return 'apiKey';
  if(/(?:sessionid|sessionkey|sessiontoken|sid)$/.test(k))return 'session';
  if(/(?:token|jwt|assertion|samlresponse)$/.test(k))return 'token';
  if(/(?:secret|secretkey|clientsecret|credential|credentials)$/.test(k))return 'secret';
  if(/(?:community|communitystring)$/.test(k))return 'community';
  if(/(?:psk|presharedkey)$/.test(k))return 'psk';
  if(/^(?:authorization|proxyauthorization)$/.test(k))return 'authorization';
  if(/^(?:cookie|setcookie)$/.test(k))return 'cookie';
  return null;
}
const scalar=/(?:"((?:\\[^\r\n]|[^"\\\r\n])*)"|'((?:\\[^\r\n]|[^'\\\r\n])*)'|\{((?:[^}\r\n]|\}\})*)\}|([^\s,;}\]<>]+))/.source;
const scalarKey=/(?<![\p{L}\p{N}_?&%.-])["']?([A-Za-z][A-Za-z0-9_.-]{0,100}(?:[ ](?:ID|Name|Password|Secret|Key|String))?)["']?[ \t]*[:=][ \t]*/u.source;
const optionKey=/(?<![\w-])--?([A-Za-z][A-Za-z0-9_-]{0,100})(?:[ \t]+|=)/.source;
const queryExtra=/^(?:key|sig|signature|auth|code|credential|credentials|samlresponse|assertion|jwt|ticket|clientid|userid|username|user|email|xamzsignature|xamzcredential|xamzsecuritytoken|xgoogsignature|xgoogcredential|sastoken)$/i;
const queryName=(s:string)=>{try{return decodeURIComponent(s).replace(/[-_.]/g,'');}catch{return s.replace(/[-_.]/g,'');}};
const userKey=/^(?:user(?:name|id)?|login(?:name)?|account(?:name)?|uid|binduser|dbuser|dbusername|databaseuser|principal|samaccountname|benutzer(?:name|id)?|konto(?:name)?)$/i;
const hostKey=/^(?:hostname|host|server|computername|node(?:name)?|dbhost|databasehost|endpoint)$/i;
// Keys and labels must not be changed by repeated-secret propagation.
// Directly recognized value spans can still take priority inside nested
// configs. This is only a guard against replacing a key's own spelling.
export function configurationKeys(source:string):Uint8Array{
  const mask=new Uint8Array(source.length);
  for(const m of source.matchAll(new RegExp('(?='+scalarKey+scalar+')','gidu'))){
    const range=m.indices?.[1];if(range)mask.fill(1,range[0],range[1]);
  }
  for(const m of source.matchAll(/<\/?([A-Za-z][\w.-]{0,100})(?=[\s>\/])/gdu)){
    const range=m.indices![1]!;mask.fill(1,range[0],range[1]);
  }
  for(const m of source.matchAll(/[?&]([^=&#\s"'<>]{1,160})=/gdu)){
    const range=m.indices![1]!;mask.fill(1,range[0],range[1]);
  }
  return mask;
}
// Grouped variants are literals, never administrator-provided regexes.
// Escaped pipes and backslashes preserve previously configured literals.
export function splitVariants(line:string):string[]{
  const parts:string[]=[];let value='';
  for(let i=0;i<line.length;i++){
    if(line[i]==='\\'&&(line[i+1]==='|'||line[i+1]==='\\'))value+=line[++i];
    else if(line[i]==='|'){if(value.trim())parts.push(value.trim());value='';}
    else value+=line[i];
  }
  if(value.trim())parts.push(value.trim());
  return parts;
}
const foldTerm=(s:string,accent:boolean)=>{
  let v=s.normalize('NFKD').toLowerCase();
  if(accent)v=v.replace(/\p{M}/gu,'').replace(/ß/g,'ss');
  return v;
};
function literalSpans(source:string,terms:string[],settings:DetectionSettings):Span[]{
  const groups=terms.map(t=>settings.groupTerms?splitVariants(t):[t.trim()]);
  for(const term of settings.additionalTerms??[])if(term.trim())groups.push([term.trim()]);
  const variants=new Map<string,string>();
  const accent=settings.accentInsensitive===true;
  for(const group of groups){
    const canonical=foldTerm(group[0]??'',accent);
    for(const term of group){
      if(!term)continue;
      if(term.length>160)throw new Error('Begriff zu lang.');
      const value=foldTerm(term,accent);
      const old=variants.get(value);
      if(old&&old!==canonical){
        // Account profile names may duplicate a centrally configured variant.
        // Keep the first centrally configured identity, never replace it.
        continue;
      }
      variants.set(value,canonical);
    }
  }
  if(variants.size>402)throw new Error('Zu viele Begriffsvarianten.');
  if(!variants.size)return [];
  let shadow='';const starts:number[]=[],ends:number[]=[];
  for(const m of source.matchAll(/\P{M}\p{M}*|\p{M}+/gu)){
    const value=foldTerm(m[0],accent);
    shadow+=value;
    for(let i=0;i<value.length;i++){starts.push(m.index!);ends.push(m.index!+m[0].length);}
  }
  const keys=[...variants.keys()].filter(Boolean).sort((a,b)=>b.length-a.length);
  if(!keys.length)return [];
  const re=new RegExp('(?<![\\p{L}\\p{N}_\\p{M}])(?:'+keys.map(escapeRegex).join('|')+')(?![\\p{L}\\p{N}_\\p{M}])','gu');
  const spans:Span[]=[];
  for(const m of shadow.matchAll(re)){
    const start=starts[m.index!],end=ends[m.index!+m[0].length-1];
    spans.push({start,end,value:source.slice(start,end),kind:'term',priority:80,canonical:variants.get(m[0])});
  }
  return spans;
}
export function detect(source:string,terms:string[],options:Record<Kind,boolean>,settings:DetectionSettings={}):Span[]{
  const result:Span[]=[];
  const push=(start:number,value:string,kind:Kind,priority=50)=>{
    if(!options[kind]||!value||start<0)return;
    if(result.length>=180_000)throw new Error('Zu viele Fundstellen. Bitte Text aufteilen.');
    result.push({start,end:start+value.length,value,kind,priority});
  };
  const scan=(re:RegExp,kind:Kind,group=0,priority=50,check?:(v:string,m:RegExpMatchArray)=>boolean)=>{
    if(!options[kind])return;
    for(const m of source.matchAll(re)){
      const v=m[group],idx=m.indices?.[group]?.[0];
      if(v&&idx!==undefined&&(!check||check(v,m)))push(idx,v,kind,priority);
    }
  };
  const emit=(m:RegExpMatchArray,group:number,kind:Kind,priority:number)=>{
    const value=m[group],start=m.indices?.[group]?.[0];
    if(value&&start!==undefined)push(start,value,kind,priority);
  };
  function cookies(header:string,offset:number,setCookie:boolean){
    let pairs=0;
    for(const c of header.matchAll(/(?:^|;[ \t]*)([^=;\s]+)[ \t]*=[ \t]*(?:"([^"\r\n]*)"|([^;\r\n]*))/gd)){
      pairs++;
      if(setCookie&&/^(?:path|domain|expires|max-age|samesite|priority)$/i.test(c[1]))continue;
      const g=c[2]!==undefined?2:3,v=c[g].trimEnd();
      if(v)push(offset+c.indices![g]![0],v,'cookie',135);
    }
    if(!pairs&&header.trim()){
      const value=header.trim();push(offset+header.indexOf(value),value,'cookie',135);
    }
  }
  const emitScalar=(m:RegExpMatchArray,kind:Kind)=>{
    const g=[2,3,4,5].find(i=>m[i]!==undefined);
    if(g===undefined||!m[g])return;
    const v=m[g],offset=m.indices![g]![0];
    if(kind==='cookie'){if(g!==5)cookies(v,offset,/^set[-_]?cookie$/i.test(m[1]));return;}
    if(kind==='authorization'){
      const auth=/^(?:Bearer|Basic|Digest|Negotiate|NTLM|Token|ApiKey)[ \t]+/i.exec(v);
      if(auth){push(offset+auth[0].length,v.slice(auth[0].length),kind,120);return;}
      if(/^(?:Bearer|Basic|Digest|Negotiate|NTLM|Token|ApiKey)$/i.test(v))return;
    }
    if(!/^[|>][+-]?\d?$/.test(v)&&!(kind==='privateKey'&&v.startsWith('-----BEGIN')))push(offset,v,kind,120);
  };
  for(const re of [new RegExp('(?='+scalarKey+scalar+')','gidu'),new RegExp(optionKey+scalar,'gidu')]){
    for(const m of source.matchAll(re)){
      const kind=keyKind(m[1]);
      if(kind)emitScalar(m,kind);
      else{
        const key=m[1].replace(/[-_. ]/g,'');
        const g=[2,3,4,5].find(i=>m[i]!==undefined);
        if(g===undefined)continue;
        if(userKey.test(key)&&!m[g].includes('\\')&&!m[g].includes('@')&&!valid4(m[g])&&!canonical6(m[g]))emit(m,g,'username',99);
        else if(hostKey.test(key)&&/^[\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*\.?$/u.test(m[g])&&!valid4(m[g])&&!technical.has(fold(m[g])))emit(m,g,m[g].includes('.')?'domain':'hostname',97);
      }
    }
  }
  // Unquoted standalone ENV/INI assignments may contain spaces or commas.
  // Stop before a comment, additional assignment or shell operator.
  for(const m of source.matchAll(/^[ \t]*(?:export[ \t]+)?([A-Za-z][\w.-]{0,100})[ \t]*=[ \t]*([^"'{\s][^\r\n]*?)[ \t]*\r?$/gmdu)){
    const kind=keyKind(m[1]);if(!kind||kind==='authorization'||kind==='cookie')continue;
    const value=m[2].split(/[ \t]+(?:#|[A-Za-z][\w.-]*[ \t]*=)|[ \t]*(?:&&|\|\||;)/,1)[0].trimEnd();
    if(value&&!(kind==='privateKey'&&value.startsWith('-----BEGIN')))push(m.indices![2]![0],value,kind,126);
  }
  // Unquoted YAML values with spaces, and ADO/ODBC connection-string values.
  for(const m of source.matchAll(/^[ \t]*([A-Za-z][\w.-]{0,100})[ \t]*:[ \t]*([^"'|>{\[\s][^\r\n]*?)[ \t]*(?:[ \t]+#[^\r\n]*)?\r?$/gmdu)){
    const kind=keyKind(m[1]);if(kind&&kind!=='authorization'&&kind!=='cookie'&&!(kind==='privateKey'&&m[2].startsWith('-----BEGIN')))emit(m,2,kind,126);
  }
  for(const m of source.matchAll(/(?:^|;)[ \t]*([A-Za-z][\w.-]*(?: [A-Za-z]+)?)[ \t]*=[ \t]*([^"'{;\s][^;"'\r\n]*)(?=;|["']|$)/gimdu)){
    // A standalone log/ENV line is not a connection string. Only fields
    // adjacent to a semicolon qualify for the unquoted multiword rule.
    if(!m[0].startsWith(';')&&source[m.index!+m[0].length]!==';')continue;
    const kind=keyKind(m[1]),value=m[2].trimEnd();
    if(kind&&kind!=='cookie'&&kind!=='authorization')push(m.indices![2]![0],value,kind,126);
    else if(userKey.test(m[1].replace(/ /g,''))&&!value.includes('\\')&&!value.includes('@'))push(m.indices![2]![0],value,'username',99);
  }
  for(const m of source.matchAll(/<([A-Za-z][\w.-]{0,100})(?:[ \t][^<>\r\n]{0,500})?>([^<]{1,32000})<\/\1[ \t]*>/gidu)){
    const kind=keyKind(m[1]);
    if(kind){
      if(kind==='privateKey'&&m[2].includes('-----BEGIN '))continue;
      if(kind==='cookie'){cookies(m[2],m.indices![2]![0],false);continue;}
      for(const line of m[2].matchAll(/[^\r\n]+/gd)){
        const value=line[0].trim();
        if(value)push(m.indices![2]![0]+line.index!+line[0].indexOf(value),value,kind,125);
      }
    }else if(userKey.test(m[1])&&!m[2].includes('\\')&&!m[2].includes('@'))emit(m,2,'username',99);
  }
  for(const m of source.matchAll(/<([A-Za-z][\w.-]{0,100})[^<>]*><!\[CDATA\[([\s\S]*?)\]\]><\/\1\s*>/gidu)){
    const kind=keyKind(m[1]);if(!kind)continue;
    for(const line of m[2].matchAll(/[^\r\n]+/gd))push(m.indices![2]![0]+line.index!,line[0],kind,130);
  }
  for(const m of source.matchAll(/^([ \t]*)([A-Za-z][\w.-]{0,100})[ \t]*:[ \t]*[|>][+-]?\d?[ \t]*(?:#[^\r\n]*)?\r?$/gmdu)){
    const kind=keyKind(m[2]);if(!kind||!options[kind])continue;
    let pos=m.index!+m[0].length+1;
    while(pos<source.length){
      const stop=source.indexOf('\n',pos),end=stop<0?source.length:stop;
      const line=source.slice(pos,end).replace(/\r$/,'');
      const indent=/^[ \t]*/.exec(line)![0].length;
      if(line.trim()&&indent<=m[1].length)break;
      if(line.trim())push(pos+indent,line.slice(indent),kind,130);
      pos=end+1;
    }
  }
  for(const m of source.matchAll(/(?:^|[\s\[])((?:Proxy-)?Authorization)[ \t]*:[ \t]*(?:(Bearer|Basic|Digest|Negotiate|NTLM|Token|ApiKey)[ \t]+)?([^\r\n]+)/gimdu)){
    const v=m[3].trimEnd();if(v&&!/^["']/.test(v))push(m.indices![3]![0],v,'authorization',132);
  }
  scan(/(?<![\p{L}\p{N}_-])Bearer[ \t]+([A-Za-z0-9._~+\/=-]{4,})(?![\p{L}\p{N}_-])/gidu,'authorization',1,122);
  scan(/(?<![\p{L}\p{N}_-])Basic[ \t]+([A-Za-z0-9+\/]{8,}={0,2})(?![\p{L}\p{N}_-])/gidu,'authorization',1,122);
  scan(/\b(?:snmp-server[ \t]+community|rocommunity6?|rwcommunity6?)[ \t]+([^ \t\r\n;]+)\b/gidu,'community',1,125);
  scan(/(?<![\w.-])(eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{8,})(?![\w.-])/gdu,'token',1,121);
  for(const m of source.matchAll(/(?:^|[\s\[])(Set-Cookie|Cookie)[ \t]*:[ \t]*([^\r\n]+)/gimdu)){
    if(!/^["']/.test(m[2]))cookies(m[2],m.indices![2]![0],/^set-cookie$/i.test(m[1]));
  }
  let pem=false;
  for(const m of source.matchAll(/[^\r\n]*(?:\r\n|\n|\r|$)/g)){
    const line=m[0].replace(/[\r\n]+$/,'');
    if(/-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----/.test(line)){pem=!/-----END [A-Z0-9 ]*PRIVATE KEY-----/.test(line)&&!line.includes('\\n');continue;}
    if(pem&&/-----END [A-Z0-9 ]*PRIVATE KEY-----/.test(line)){pem=false;continue;}
    if(pem&&line.trim()){
      const indent=/^[ \t]*/.exec(line)![0].length;
      push(m.index!+indent,line.slice(indent),'privateKey',150);
    }
  }
  // Escaped PEM in JSON and ENV values: keep the original literal newline escapes.
  for(const m of source.matchAll(/-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----([^\\\r\n]+?)-----END [A-Z0-9 ]*PRIVATE KEY-----/gd))
    emit(m,1,'privateKey',150);
  for(const m of source.matchAll(/-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----(\\n|\\r\\n)(.*?)(?:\1-----END [A-Z0-9 ]*PRIVATE KEY-----|(?=["'\r\n]|$))/gd)){
    let off=m.indices![2]![0];
    for(const line of m[2].split(m[1])){if(line)push(off,line,'privateKey',150);off+=line.length+m[1].length;}
  }
  for(const m of source.matchAll(/\b[a-z][a-z0-9+.-]*:\/\/([^\/?#@\s<>]+)@/gidu)){
    const info=m[1],offset=m.indices![1]![0],colon=info.indexOf(':');
    if(colon<0)push(offset,info,'username',115);
    else{push(offset,info.slice(0,colon),'username',115);push(offset+colon+1,info.slice(colon+1),'password',145);}
  }
  for(const m of source.matchAll(/[?&]([^=&#\s"'<>]{1,160})=([^&#\s"'<>]*)/gdu)){
    const key=queryName(m[1]),kind=keyKind(key);
    if(kind)emit(m,2,kind,145);else if(queryExtra.test(key))emit(m,2,'query',145);
  }
  const ipv4Re=/(?<![\p{L}\p{N}.])(?:\d{1,3}\.){3}\d{1,3}(?![\p{L}\p{N}]|\.\d)/gdu;
  const ipv6Re=/(?<![\p{L}\p{N}:])(?:[0-9a-f]{0,4}:){2,}[0-9a-f:.]*(?:%[\p{L}\p{N}_-]+)?(?![\p{L}\p{N}:])/gidu;
  const ip=(value:string,start:number,kind:'ipv4'|'ipv6')=>{
    const v=kind==='ipv6'?value.replace(/\.+$/,''):value;
    if(!(kind==='ipv4'?valid4(v):canonical6(v)))return;
    if(kind==='ipv4'&&/(?:\bversion|\brelease|\bbuild|\bv)[ \t:=]*$/i.test(source.slice(Math.max(0,start-24),start)))return;
    const suffix=/^\/(\d{1,3})(?!\d)/.exec(source.slice(start+v.length,start+v.length+6));
    if(suffix&&Number(suffix[1])<=(kind==='ipv4'?32:128)&&options.network){
      if(Number(suffix[1])===0&&['0.0.0.0','::'].includes(v))return; // public default route
      push(start,v+suffix[0],'network',93);return;
    }
    push(start,v,kind,85);
  };
  for(const m of source.matchAll(ipv6Re))ip(m[0],m.index!,'ipv6');
  for(const m of source.matchAll(ipv4Re))ip(m[0],m.index!,'ipv4');
  scan(/(?<![\p{L}\p{N}:.-])(?:[0-9a-f]{2}([:-])(?:[0-9a-f]{2}\1){4}[0-9a-f]{2}|[0-9a-f]{4}\.[0-9a-f]{4}\.[0-9a-f]{4})(?![\p{L}\p{N}:.-])/gidu,'mac',0,96);
  scan(/(?:\b(?:mac(?:[-_ ]?address|[-_ ]?adresse)?|hwaddr|ether|bssid|eui[-_ ]?48)\b[ \t:=]*)([0-9a-f]{12})(?![0-9a-f])/gidu,'mac',1,96);
  for(const m of source.matchAll(/(?<!\\)\\\\([^\\\/\s<>"|?*]+)\\([^ \t\r\n<>"|?*]+)/gdu)){
    const host=m[1],off=m.indices![1]![0];
    if(!valid4(host))push(off,host,host.includes('.')?'domain':'hostname',97);
    const rest=m[2],start=m.indices![2]![0];
    for(const seg of rest.matchAll(/[^\\\s]+/g)){
      const value=seg[0].replace(/[;,.)]+$/,'');
      if(value)push(start+seg.index!,value,'path',94);
    }
  }
  for(const m of source.matchAll(/(?<![\p{L}\p{N}_.\\/:-])([\p{L}\p{N}_.-]+)\\([\p{L}\p{N}_.@$-]+)(?![\\/\p{L}\p{N}_.@$-])/gdu)){
    emit(m,1,m[1].includes('.')?'domain':'hostname',92);emit(m,2,'username',99);
  }
  scan(/(?:\/(?:home|Users|var\/home)\/|[A-Za-z]:\\(?:Users|Documents and Settings)\\)([^\\\/\s<>"|?*]+)/gidu,'username',1,92);
  scan(/[A-Za-z]:\\(?:Users|Documents and Settings)\\([^\\\/<>"|?*\r\n]{1,160})(?=\\)/gidu,'username',1,93);
  scan(/"(?:\/(?:home|Users|var\/home)\/)([^\/"\r\n]{1,160})(?=\/)/gidu,'username',1,93);
  for(const m of source.matchAll(/"\\\\([^\\\/\s<>"|?*]+)\\([^"\r\n<>\|?*]+)"/gdu)){
    const host=m[1];if(!valid4(host))emit(m,1,host.includes('.')?'domain':'hostname',97);
    for(const seg of m[2].matchAll(/[^\\]+/g)){
      const value=seg[0];if(value.trim())push(m.indices![2]![0]+seg.index!,value,'path',95);
    }
  }
  for(const m of source.matchAll(/(?<![\w])(?:CN|OU|DC|O|C|UID|L|ST)=(?:\\.|[^,;\r\n<>])+?(?:,[ \t]*(?:CN|OU|DC|O|C|UID|L|ST)=(?:\\.|[^,;\r\n<>])+)+/gidu)){
    for(const part of m[0].matchAll(/(?:^|,[ \t]*)(?:CN|OU|DC|O|C|UID|L|ST)=((?:\\.|[^,])+)/gidu)){
      const value=part[1].trimEnd().replace(/["']$/,'');
      const leading=/^["']/.test(value)?1:0;
      if(value.length>leading)push(m.index!+part.indices![1]![0]+leading,value.slice(leading),'ldap',98);
    }
  }
  scan(new RegExp("[\\p{L}\\p{N}._%+!#$&*\\x27/=?^_\\x60{|}~-]+@"+domainPattern,'gidu'),'email',0,90);
  scan(new RegExp('(?<![\\p{L}\\p{N}_.-])'+domainPattern+'(?![\\p{L}\\p{N}_-]|\\.[\\p{L}\\p{N}_-])','gidu'),'domain',0,86,v=>!fileSuffix.has(v.split('.').at(-1)!.toLowerCase())&&!/^(?:\d+\.)+\d+[a-z]$/i.test(v));
  // Full single-label host names in explicit network context and URLs.
  for(const m of source.matchAll(/\b(?:host(?:name)?|server|node|computername|ping|ssh|connect(?:ing)?[ \t]+to|connection[ \t]+to|Verbindung[ \t]+zu)[ \t:=]+([\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*)(?![\p{L}\p{N}_.-])/gidu)){
    if(!valid4(m[1])&&!technical.has(fold(m[1]))&&!nouns.has(fold(m[1])))emit(m,1,m[1].includes('.')?'domain':'hostname',97);
  }
  for(const m of source.matchAll(/\b[a-z][a-z0-9+.-]*:\/\/(?:[^\/?#@\s<>]+@)?([\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*)(?=[:\/?#\s"'<>]|$)/gidu)){
    if(!valid4(m[1]))emit(m,1,m[1].includes('.')?'domain':'hostname',97);
  }
  scan(/\b(?:srv|server|host|node|vm|dc|db|pc|client|workstation|fw|switch|router)[-_]?[\p{L}\p{N}_-]*\d[\p{L}\p{N}_-]*/gidu,'hostname',0,70);
  scan(/\b(?:user(?:name)?|login|account|benutzer(?:name)?|uid|authenticated[ \t]+as|logged[ \t]+in[ \t]+as)[ \t:=]+([\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)+)(?![@\p{L}\p{N}_.-])/gidu,'username',1,99,v=>!valid4(v));
  const phoneCheck=(v:string)=>{
    const digits=v.replace(/\D/g,'');
    return digits.length>=7&&digits.length<=18&&!/^\d{4}-\d{2}-\d{2}$/.test(v)&&!/\d{2}:\d{2}/.test(v);
  };
  scan(/(?<![\p{L}\p{N}_.:+-])(?:\+[1-9]\d{0,2}|00[1-9]\d{0,2})[ \t-]*(?:\(0\)[ \t-]*)?(?:\(?\d{1,5}\)?[ \t\/-]+)?\d{3,10}(?:[ \t-]+\d{1,5}){0,3}(?![\p{L}\p{N}_.:])/gdu,'phone',0,74,phoneCheck);
  scan(/(?<![\p{L}\p{N}_.:+-])0[1-9]\d{1,5}(?:[ \t]*\/[ \t]*|[ \t]+|-)\d{3,10}(?:[ \t-]+\d{1,5}){0,2}(?![\p{L}\p{N}_.:])/gdu,'phone',0,73,phoneCheck);
  scan(/\b(?:tel(?:efon)?\.?|phone|mobil(?:telefon)?|fax|durchwahl)[ \t.:=]*((?:\+|00)?\d[\d() \t\/-]{5,29}\d)(?![\d.:])/gidu,'phone',1,76,phoneCheck);
  const idRules:[Kind,RegExp][]=[
    ['ticket',/\b(?:(?:ticket|incident|request|change|störung|anfrage)(?:[-_ ]?(?:nummer|nr\.?|id|number|no\.?))?)[ \t:#=]+([A-Z0-9][A-Z0-9#._/-]{2,63})(?![\w.-])/gidu],
    ['ticket',/(?<![\w.-])((?:INC|REQ|RITM|CHG|SCTASK|TASK|TKT|SR|RFC|CRQ)[-_]?\d{3,20})(?![\w.-])/gidu],
    ['personnel',/\b(?:personalnummer|personal[-_ ]?nr\.?|employee[-_ ]?(?:id|number))[ \t:#=]*([A-Z0-9][A-Z0-9._/-]{1,63})/gidu],
    ['customer',/\b(?:kundennummer|kunden[-_ ]?nr\.?|customer[-_ ]?(?:id|number))[ \t:#=]*([A-Z0-9][A-Z0-9._/-]{1,63})/gidu],
    ['contract',/\b(?:vertragsnummer|vertrags[-_ ]?nr\.?|contract[-_ ]?(?:id|number))[ \t:#=]*([A-Z0-9][A-Z0-9._/-]{1,63})/gidu]
  ];
  for(const [kind,re] of idRules)scan(re,kind,1,88,v=>/\d/.test(v));
  const ibanLengths:Record<string,number>={DE:22,AT:20,CH:21,GB:22,FR:27,IT:27,ES:24,NL:18,BE:16,PL:28,PT:25,LU:20,IE:22,SE:24,NO:15,DK:18,FI:18,CZ:24,SK:24,HU:28,RO:24,GR:27,TR:26,IS:26,LI:21,HR:21,SI:19,EE:20,LV:21,LT:20,MT:31,CY:28,BG:22,SA:24,AE:23};
  if(options.iban)for(const m of source.matchAll(/(?<![\p{L}\p{N}])([A-Z]{2}\d{2})(?:[ \t]?[A-Z0-9]){11,30}(?![\p{L}\p{N}])/gidu)){
    const expected=ibanLengths[m[1].slice(0,2).toUpperCase()];if(!expected)continue;
    let count=0,end=0;
    for(;end<m[0].length&&count<expected;end++)if(!/\s/.test(m[0][end]))count++;
    if(count!==expected||/[A-Z0-9]/i.test(m[0][end]??''))continue;
    push(m.index!,m[0].slice(0,end),'iban',94);
  }
  scan(/\b(?:BIC|SWIFT(?:[- ]?Code)?)[ \t:=]*([A-Z]{6}[A-Z0-9]{2}(?:[A-Z0-9]{3})?)(?![A-Z0-9])/gidu,'bic',1,95);
  scan(/(?<![\p{L}\p{N}])[\p{L}][\p{L}\p{M}.'’ -]{1,70}(?:straße|strasse|str\.|weg|platz|allee|gasse|ring|chaussee)[ \t]+\d{1,5}[a-z]?(?:[ \t]*\/[ \t]*\d{1,4})?(?![\p{L}\p{N}])/gidu,'address',0,78);
  scan(/(?:^|[,;\n])[ \t]*(\d{5}[ \t]+[\p{Lu}][\p{L}\p{M}-]*(?:[ \t]+(?:am|im|an|der|bei|Bad|Sankt|St\.)[ \t]+[\p{L}\p{M}-]+)?)(?![\p{L}\p{N}])/gmdu,'address',1,78);
  scan(/(?:^|[ \t])(?:Anschrift|Postanschrift|Adresse|Postal[ \t]+address|Address)[ \t]*:[ \t]*([^\r\n;]{5,200})/gimdu,'address',1,80,v=>/\d/.test(v)&&/\p{L}/u.test(v));
  scan(/(?<![\p{L}\p{N}])\d{1,6}[ \t]+[\p{L}][\p{L}\p{M}.'’ -]{1,65}[ \t]+(?:Street|St\.|Road|Rd\.|Avenue|Ave\.|Boulevard|Lane|Drive|Court|Way)(?![\p{L}\p{N}])/gidu,'address',0,78);
  scan(/\b(?:extension|ext\.?|Durchwahl)[ \t.:=]+(\d{1,6})(?!\d)/gidu,'phone',1,76);
  if(options.term)result.push(...literalSpans(source,terms,settings));
  const plausible=(v:string)=>v.split(/[ \t]+/).map(fold).every(p=>!technical.has(p)&&!nouns.has(p));
  if(options.name){
    scan(new RegExp('(?:\\b(?:Herrn?|Frau|Dr\\.|Prof\\.|Mr\\.|Ms\\.|Mrs\\.)[ \\t]+)('+namePart+'(?:[ \\t]+'+namePart+')?)(?![\\p{L}\\p{N}_])','gidu'),'name',1,45,plausible);
    scan(new RegExp('(?:\\b(?:Name|Kontaktperson|Ansprechpartner|Mitarbeiter|Benutzer|Kunde|Bearbeiter|Autor|Owner)[ \\t]*[:=]?[ \\t]+)('+namePart+'[ \\t]+'+namePart+')(?![\\p{L}\\p{N}_])','gidu'),'name',1,43,plausible);
    scan(new RegExp('(?<![\\p{L}\\p{N}_])(?=('+titlePart+'[ \\t]+'+titlePart+')(?![\\p{L}\\p{N}_]))','gdu'),'name',1,40,v=>plausible(v)&&firstNames.has(fold(v.split(/[ \t]+/)[0].split('-')[0])));
    scan(/(?<![\p{L}\p{N}_])(?=([\p{Lu}]{2,40}[ \t]+[\p{Lu}][\p{Lu}\p{M}-]{1,40})(?![\p{L}\p{N}_]))/gdu,'name',1,40,v=>plausible(v)&&firstNames.has(fold(v.split(/[ \t]+/)[0])));
  }
  // Protect the status phrase, not the whole log line: real addresses
  // elsewhere on that line must still be detected.
  const errors=new Uint8Array(source.length);
  for(const m of source.matchAll(/(?:\bHTTP(?:\/\d(?:\.\d)?)?[ \t]+[1-5]\d\d(?:[ \t]+(?:Bad Gateway|Service Unavailable|Internal Server Error|Not Found|Forbidden|Unauthorized|Gateway Timeout))?|\b[1-5]\d\d[ \t]+(?:Bad Gateway|Service Unavailable|Internal Server Error|Not Found|Forbidden|Unauthorized|Gateway Timeout))\b/gi))
    errors.fill(1,m.index!,m.index!+m[0].length);
  return result.filter(s=>s.kind!=='address'||!errors.subarray(s.start,s.end).includes(1));
}
