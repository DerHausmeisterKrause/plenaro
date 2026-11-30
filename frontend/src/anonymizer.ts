// All user text and reversible associations remain in browser RAM.
export const MAX_TEXT=100_000;
export type Kind='email'|'domain'|'ipv4'|'ipv6'|'name'|'term';
export type Association={original:string;alias:string;kind:Kind};
type Span={start:number;end:number;kind:Kind;value:string};
const escapeRegex=(v:string)=>v.replace(/[.*+?^$(){}|[\]\\]/g,'\\$&');
const ipv4=/\b(?:\d{1,3}\.){3}\d{1,3}\b/g;
const ipv6=/(?<![\p{L}\p{N}:])(?:[0-9a-f]{0,4}:){2,}[0-9a-f:.]*(?:%[\p{L}\p{N}_-]+)?(?![\p{L}\p{N}:])/giu;
const label='[\\p{L}\\p{N}](?:[\\p{L}\\p{N}-]{0,61}[\\p{L}\\p{N}])?';
const domainPattern='(?:'+label+'\\.)+[\\p{L}][\\p{L}\\p{N}-]{1,62}';
const email=new RegExp('[\\p{L}\\p{N}._%+!#$&*\\x27/=?^_\\x60{|}~-]+@'+domainPattern,'giu');
const domain=new RegExp('(?<![\\p{L}\\p{N}_.-])'+domainPattern+'(?![\\p{L}\\p{N}_-])','giu');
const namePart='\\p{Lu}[\\p{Ll}\\p{M}]{1,}(?:[-\\x27]\\p{Lu}[\\p{Ll}\\p{M}]+)*';
const names=new RegExp('(?<![\\p{L}\\p{N}_])'+namePart+'[ \\t]+'+namePart+'(?![\\p{L}\\p{N}_])','gu');
const titled=new RegExp('(?:\\b(?:Herrn?|Frau|Dr\\.|Prof\\.|Mr\\.|Ms\\.|Mrs\\.)[ \\t]+)('+namePart+'(?:[ \\t]+'+namePart+')?)(?![\\p{L}\\p{N}_])','gu');
function valid4(s:string){return s.split('.').every(n=>Number(n)<=255);}
function valid6(s:string){try{return s.includes(':')&&new URL('http://['+s.split('%')[0]+']/').hostname.startsWith('[');}catch{return false;}}
function termsRegex(terms:string[]){
  const values=[...new Set(terms.map(x=>x.trim()).filter(Boolean))].sort((a,b)=>b.length-a.length);
  return values.length?new RegExp('(?<![\\p{L}\\p{N}_])(?:'+values.map(escapeRegex).join('|')+')(?![\\p{L}\\p{N}_])','giu'):null;
}
function randomId(){const bytes=new Uint8Array(8);crypto.getRandomValues(bytes);return [...bytes].map(x=>x.toString(16).padStart(2,'0')).join('');}
export class LocalAnonymizer{
  private associations=new Map<string,Association>();
  private aliases=new Map<string,Association>();
  private nonce=randomId();
  private serial=0;
  private ipSerial=0;
  get entries(){return [...this.associations.values()];}
  clear(){this.associations.clear();this.aliases.clear();this.nonce=randomId();this.serial=0;this.ipSerial=0;}
  private aliasFor(original:string,kind:Kind,source:string):string{
    const previous=this.associations.get(original);
    if(previous)return previous.alias;
    if(this.associations.size>=5000)throw new Error('Zu viele Zuordnungen. Bitte einen neuen Vorgang beginnen.');
    let alias='';
    do{
      const i=++this.serial;
      if(kind==='ipv4'){
        if(this.ipSerial>=762)throw new Error('Zu viele unterschiedliche IPv4-Adressen für die reservierten Beispielnetze. Vorgang aufteilen.');
        const n=this.ipSerial++;
        alias=['192.0.2','198.51.100','203.0.113'][Math.floor(n/254)]+'.'+(n%254+1);
      }else if(kind==='ipv6'){
        alias='2001:db8:'+this.nonce.slice(0,4)+':'+this.nonce.slice(4,8)+'::'+i.toString(16);
      }else if(kind==='domain'){
        alias='host-'+this.nonce+'-'+i+'.invalid';
      }else if(kind==='email'){
        const host=original.slice(original.lastIndexOf('@')+1);
        alias='mail-'+this.nonce+'-'+i+'@'+this.aliasFor(host,'domain',source);
      }else{
        alias=(kind==='name'?'Person-':'Begriff-')+this.nonce+'-'+i;
      }
    }while(source.toLowerCase().includes(alias.toLowerCase())||this.aliases.has(alias.toLowerCase())||this.associations.has(alias));
    const entry={original,alias,kind};
    this.associations.set(original,entry);this.aliases.set(alias.toLowerCase(),entry);
    return alias;
  }
  anonymize(source:string,terms:string[],detectNames=true):string{
    if(source.length>MAX_TEXT)throw new Error('Text zu lang.');
    const candidates:Span[]=[];
    const add=(regex:RegExp,kind:Kind,check:(s:string)=>boolean=()=>true,group=0)=>{
      for(const m of source.matchAll(regex)){
        const raw=m[group];
        const value=kind==='ipv6'?raw?.replace(/\.+$/,''):raw;
        if(!value||!check(value))continue;
        const start=m.index!+(group?m[0].lastIndexOf(value):0);
        candidates.push({start,end:start+value.length,value,kind});
      }
    };
    add(email,'email');add(ipv6,'ipv6',valid6);add(ipv4,'ipv4',valid4);add(domain,'domain');
    const literals=termsRegex(terms);if(literals)add(literals,'term');
    if(detectNames){add(titled,'name',()=>true,1);add(names,'name');}
    const occupied=new Uint8Array(source.length);
    const aliasRegex=this.aliasRegex();
    if(aliasRegex)for(const m of source.matchAll(aliasRegex))occupied.fill(1,m.index!,m.index!+m[0].length);
    const accepted:Span[]=[];
    for(const s of candidates){
      if(occupied.subarray(s.start,s.end).includes(1))continue;
      occupied.fill(1,s.start,s.end);accepted.push(s);
    }
    accepted.sort((a,b)=>a.start-b.start);
    let output='',offset=0;
    for(const s of accepted){
      output+=source.slice(offset,s.start)+this.aliasFor(s.value,s.kind,source);
      offset=s.end;
    }
    return output+source.slice(offset);
  }
  private aliasRegex(){
    const entries=[...this.aliases.values()].sort((a,b)=>b.alias.length-a.alias.length);
    const patterns=entries.map(x=>{
      const token=escapeRegex(x.alias);
      if(x.kind==='ipv6')return '(?<![\\p{L}\\p{N}:])'+token+'(?![\\p{L}\\p{N}:])';
      if(x.kind==='ipv4')return '(?<![\\p{L}\\p{N}.])'+token+'(?![\\p{L}\\p{N}]|\\.\\d)';
      return '(?<![\\p{L}\\p{N}_-])'+token+'(?![\\p{L}\\p{N}_-])';
    });
    return patterns.length?new RegExp(patterns.join('|'),'giu'):null;
  }
  restore(source:string):string{
    if(source.length>MAX_TEXT)throw new Error('Text zu lang.');
    const regex=this.aliasRegex();
    return regex?source.replace(regex,value=>this.aliases.get(value.toLowerCase())?.original??value):source;
  }
}
