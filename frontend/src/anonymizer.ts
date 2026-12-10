// All user text, variants and reversible associations remain in browser RAM.
import {defaultOptions,detect,configurationKeys,escapeRegex,normalize,secretKinds,type Kind,type Options,type Span,type DetectionSettings} from './anonymizerRules';
import {PrefixMapper} from './anonymizerNetwork';
export {categoryLabels,defaultOptions,secretKinds,type Kind,type Options} from './anonymizerRules';
export const MAX_TEXT=500_000;
export const MAX_OUTPUT=3_000_000;
export type Association={original:string;alias:string;kind:Kind;variants:string[]};
export type Counts=Partial<Record<Kind,number>>;
const randomId=()=>{const bytes=new Uint8Array(8);crypto.getRandomValues(bytes);return [...bytes].map(x=>x.toString(16).padStart(2,'0')).join('');};
const keyOf=(kind:Kind,value:string,canonical?:string)=>(secretKinds.has(kind)?'secret-value':kind)+'\0'+(canonical??normalize(kind,value));
export class LocalAnonymizer{
  private associations=new Map<string,Association>();
  private aliases=new Map<string,Association>();
  private occurrences=new Map<string,string[]>();
  private batches=new Map<string,Map<string,string[]>>();
  private nonce=randomId();
  private serial=0;
  private ipSerial=0;
  private networkMasks=new Map<number,PrefixMapper>();
  private stats:Counts={};
  private ambiguous=0;
  get entries(){return [...this.associations.values()].map(x=>({...x,variants:[...x.variants]}));}
  get counts(){return {...this.stats};}
  get ambiguousRestorations(){return this.ambiguous;}
  clear(){this.associations.clear();this.aliases.clear();this.occurrences.clear();this.batches.clear();this.nonce=randomId();this.serial=0;this.ipSerial=0;this.networkMasks.clear();this.stats={};this.ambiguous=0;}
  private aliasFor(original:string,kind:Kind,sourceLower:string,canonical?:string):string{
    const key=keyOf(kind,original,canonical);
    const previous=this.associations.get(key);
    if(previous){
      if(!previous.variants.includes(original)){
        const updated={...previous,variants:[...previous.variants,original]};
        this.associations.set(key,updated);this.aliases.set(updated.alias.toLowerCase(),updated);
      }
      return previous.alias;
    }
    if(this.associations.size>=5000)throw new Error('Zu viele Zuordnungen. Bitte einen neuen Vorgang beginnen.');
    let alias='';
    const family=kind==='ipv4'||kind==='network'&&!original.includes(':')?32:
      kind==='ipv6'||kind==='network'?128:0;
    const mask=this.networkMasks.get(family);
    if(mask!==undefined){
      alias=mask.transform(original);
      if(sourceLower.includes(alias.toLowerCase())||this.aliases.has(alias.toLowerCase()))
        throw new Error('Netzwerk-Ersatz kollidiert. Bitte neuen Vorgang beginnen.');
      const entry={original,alias,kind,variants:[original]};
      this.associations.set(key,entry);this.aliases.set(alias.toLowerCase(),entry);
      return alias;
    }
    do{
      const i=++this.serial;
      if(kind==='ipv4'||kind==='network'&&!original.includes(':')){
        if(this.ipSerial>=762)throw new Error('Zu viele unterschiedliche IPv4-Adressen für die reservierten Beispielnetze. Vorgang aufteilen.');
        const n=this.ipSerial++;
        alias=['192.0.2','198.51.100','203.0.113'][Math.floor(n/254)]+'.'+(n%254+1);
        if(kind==='network')alias+='/'+Number(original.split('/')[1]);
      }else if(kind==='ipv6'||kind==='network'){
        alias='2001:db8:'+this.nonce.slice(0,4)+':'+this.nonce.slice(4,8)+'::'+i.toString(16);
        if(kind==='network')alias+='/'+Number(original.split('/')[1]);
      }else if(kind==='mac'){
        const hex=this.nonce.slice(0,4)+i.toString(16).padStart(6,'0');
        alias='02:'+hex.match(/../g)!.join(':');
      }else if(kind==='domain'){
        alias='host-'+this.nonce+'-'+i+'.invalid';
      }else if(kind==='email'){
        const host=original.slice(original.lastIndexOf('@')+1);
        alias='mail-'+this.nonce+'-'+i+'@'+this.aliasFor(host,'domain',sourceLower);
      }else{
        const prefix:Partial<Record<Kind,string>>={name:'Person',term:'Begriff',hostname:'Host',username:'User',
          phone:'Telefon',ldap:'DN',path:'Pfad',ticket:'Ticket',personnel:'Personal',customer:'Kunde',contract:'Vertrag',iban:'IBAN',bic:'BIC',address:'Adresse'};
        alias=secretKinds.has(kind)?'X-'+this.nonce+'-'+i+'-Z':(prefix[kind]??'Value')+'-'+this.nonce+'-'+i;
      }
    }while(sourceLower.includes(alias.toLowerCase())||this.aliases.has(alias.toLowerCase()));
    const entry={original,alias,kind,variants:[original]};
    this.associations.set(key,entry);this.aliases.set(alias.toLowerCase(),entry);
    return alias;
  }
  private aliasRegex(){
    const entries=[...this.aliases.values()].sort((a,b)=>b.alias.length-a.alias.length);
    const patterns=entries.map(x=>{
      const token=escapeRegex(x.alias);
      if(x.kind==='ipv6'||x.kind==='network'&&x.alias.includes(':'))
        return '(?<![\\p{L}\\p{N}:])'+token+'(?![\\p{L}\\p{N}:])';
      if(x.kind==='ipv4'||x.kind==='network')
        return '(?<![\\p{L}\\p{N}.])'+token+'(?![\\p{L}\\p{N}]|\\.\\d)';
      if(x.kind==='mac')return '(?<![\\p{L}\\p{N}:])'+token+'(?![\\p{L}\\p{N}:])';
      // Random session nonce plus a fixed terminator permits restoration
      // even when a repeated secret was embedded within another value.
      if(secretKinds.has(x.kind))return token;
      return '(?<![\\p{L}\\p{N}_-])'+token+'(?![\\p{L}\\p{N}_-])';
    });
    return patterns.length?new RegExp(patterns.join('|'),'giu'):null;
  }
  anonymize(source:string,terms:string[],detectNames:boolean|Options=true,settings:DetectionSettings={}):string{
    if(source.length>MAX_TEXT)throw new Error('Text zu lang. Bitte in Abschnitte aufteilen.');
    const options={...defaultOptions,...(typeof detectNames==='boolean'?{name:detectNames}:detectNames)};
    const snapshot={associations:new Map(this.associations),aliases:new Map(this.aliases),serial:this.serial,ipSerial:this.ipSerial,networkMasks:new Map([...this.networkMasks].map(([bits,mapper])=>[bits,mapper.clone()]))};
    this.stats={};this.ambiguous=0;
    try{
      const candidates=detect(source,terms,options,settings);
      const known=this.aliasRegex(),existing=new Map<number,number>();
      const aliasMask=new Uint8Array(source.length);
      if(known)for(const m of source.matchAll(known)){existing.set(m.index!,m.index!+m[0].length);aliasMask.fill(1,m.index!,m.index!+m[0].length);}
      const insideAlias=(span:Span)=>aliasMask.subarray(span.start,span.end).every(x=>x===1);
      // Propagate nontrivial labelled secrets to unlabelled repeats. Short
      // values (e.g. '1') are only masked in context to avoid destroying logs.
      function mergeSecrets(spans:Span[]):Span[]{
        const merged:Span[]=[];
        for(const s of spans.sort((a,b)=>a.start-b.start||b.end-a.end||b.priority-a.priority)){
          const last=merged.at(-1);
          if(last&&s.start<last.end){
            if(s.end>last.end){last.end=s.end;last.value=source.slice(last.start,last.end);}
            if(s.priority>last.priority){last.kind=s.kind;last.priority=s.priority;}
          }else merged.push({...s});
        }
        return merged;
      }
      const initial=mergeSecrets(candidates.filter(s=>secretKinds.has(s.kind)&&!insideAlias(s)));
      const secrets=new Map<string,Kind>();
      for(const s of initial)if(s.value.length>=6)secrets.set(s.value,s.kind);
      for(const entry of this.associations.values())if(secretKinds.has(entry.kind)&&options[entry.kind]&&entry.original.length>=6)
        secrets.set(entry.original,entry.kind);
      const values=[...secrets.keys()].sort((a,b)=>b.length-a.length);
      const keyMask=values.length?configurationKeys(source):new Uint8Array(source.length);
      const secretPatterns:RegExp[]=[];
      for(let i=0;i<values.length;i+=200){
        const re=new RegExp(values.slice(i,i+200).map(escapeRegex).join('|'),'gu');
        secretPatterns.push(re);
        for(const m of source.matchAll(re)){
          if(keyMask.subarray(m.index!,m.index!+m[0].length).includes(1))continue;
          if(candidates.length>=180_000)throw new Error('Zu viele Fundstellen. Bitte Text aufteilen.');
          candidates.push({start:m.index!,end:m.index!+m[0].length,value:m[0],kind:secrets.get(m[0])!,priority:110});
        }
      }
      // Merge crossing secret spans rather than leak a discarded match's tail.
      const learned=new Map<string,Kind>();
      for(const s of candidates.filter(x=>['name','hostname','username'].includes(x.kind)&&x.value.length>=3).sort((a,b)=>a.priority-b.priority))
        learned.set(s.value.toLowerCase(),s.kind);
      for(const entry of this.associations.values())if(options[entry.kind]&&['name','hostname','username'].includes(entry.kind)&&entry.original.length>=3)
        if(!learned.has(entry.original.toLowerCase()))learned.set(entry.original.toLowerCase(),entry.kind);
      const learnedValues=[...learned.keys()].sort((a,b)=>b.length-a.length);
      for(let i=0;i<learnedValues.length;i+=200){
        const re=new RegExp('(?<![\\p{L}\\p{N}_.-])(?:'+learnedValues.slice(i,i+200).map(escapeRegex).join('|')+')(?![\\p{L}\\p{N}_-]|\\.[\\p{L}\\p{N}_-])','giu');
        for(const m of source.matchAll(re)){
          const kind=learned.get(m[0].toLowerCase());if(!kind)continue;
          if(candidates.length>=180_000)throw new Error('Zu viele Fundstellen. Bitte Text aufteilen.');
          candidates.push({start:m.index!,end:m.index!+m[0].length,value:m[0],kind,priority:kind==='username'?98:kind==='hostname'?71:39});
        }
      }
      const merged=mergeSecrets(candidates.filter(s=>secretKinds.has(s.kind)&&!insideAlias(s)));
      const occupied=new Uint8Array(source.length);
      const accepted:Span[]=[];
      for(const s of merged){occupied.fill(1,s.start,s.end);accepted.push(s);}
      for(const [start,end] of existing)occupied.fill(1,start,end);
      const ordinary=candidates.filter(s=>!secretKinds.has(s.kind)).sort((a,b)=>
        b.priority-a.priority||b.value.length-a.value.length||a.start-b.start);
      for(const s of ordinary){
        if(occupied.subarray(s.start,s.end).includes(1)){
          // A configured literal may cover only a first name. Retain the
          // literal's priority but also mask any complete residual name word.
          if(s.kind==='name')for(const word of s.value.matchAll(/[^ 	]+/g)){
            const start=s.start+word.index!,end=start+word[0].length;
            if(occupied.subarray(start,end).includes(1))continue;
            occupied.fill(1,start,end);accepted.push({...s,start,end,value:word[0]});
          }
          continue;
        }
        occupied.fill(1,s.start,s.end);accepted.push(s);
      }
      accepted.sort((a,b)=>a.start-b.start);
      for(const s of accepted.filter(s=>s.kind==='network')){
        const bits=s.value.includes(':')?128:32;
        if(!this.networkMasks.has(bits)){
          if([...this.associations.values()].some(e=>e.kind===(bits===32?'ipv4':'ipv6')))
            throw new Error('Neue Netzwerke nach Einzeladressen: Bitte neuen Vorgang beginnen.');
          this.networkMasks.set(bits,new PrefixMapper());
        }
      }
      const irreversible=new Map<string,string>();
      const sourceLower=source.toLowerCase(),nextOccurrences=new Map<string,string[]>();
      const counts:Counts={};
      let output='',offset=0;
      for(const s of accepted){
        let alias:string;
        const permanent=secretKinds.has(s.kind)&&settings.reversibleSecrets===false;
        if(permanent){
          const old=irreversible.get(s.value);
          if(old)alias=old;
          else{
            do{alias='X-'+this.nonce+'-'+(++this.serial)+'-Z';}
            while(sourceLower.includes(alias.toLowerCase())||this.aliases.has(alias.toLowerCase()));
            if(this.aliases.size>=5000)throw new Error('Zu viele Zuordnungen.');
            irreversible.set(s.value,alias);
            // Store only the replacement itself for idempotence; not the
            // original, fingerprint or occurrence sequence.
            this.aliases.set(alias.toLowerCase(),{original:alias,alias,kind:s.kind,variants:[]});
          }
        }else alias=this.aliasFor(s.value,s.kind,sourceLower,s.canonical);
        const key=alias.toLowerCase();
        if(!permanent){
          if(!nextOccurrences.has(key))nextOccurrences.set(key,[]);
          nextOccurrences.get(key)!.push(s.value);
        }
        counts[s.kind]=(counts[s.kind]??0)+1;
        output+=source.slice(offset,s.start)+alias;offset=s.end;
        if(output.length>MAX_OUTPUT)throw new Error('Ausgabe zu groß. Bitte Text aufteilen.');
      }
      output+=source.slice(offset);
      if(output.length>MAX_OUTPUT)throw new Error('Ausgabe zu groß. Bitte Text aufteilen.');
      // Verify detected, nontrivial secrets do not remain in the output.
      // In an irreconcilable collision with a configuration key, return no
      // output instead of corrupting the syntax or exposing the value.
      for(const re of secretPatterns){re.lastIndex=0;if(re.test(output))
        throw new Error('Ein erkannter Geheimwert ist noch enthalten (z. B. identischer Konfigurationsschlüssel). Keine Ausgabe erzeugt. Bitte Eingabe prüfen.');}
      // Verify all high-confidence categories against unchanged output. A
      // recognised alias may contain a domain/IP/name-like substring; never
      // flag it as a new leak. Uncertain heuristics remain review-required.
      const aliases=this.aliasRegex(),covered=new Uint8Array(output.length);
      if(aliases)for(const m of output.matchAll(aliases))covered.fill(1,m.index!,m.index!+m[0].length);
      for(const s of detect(output,terms,options,settings)){
        if(covered.subarray(s.start,s.end).includes(1))continue;
        if(secretKinds.has(s.kind)||s.kind==='term'||s.priority>=90)
          throw new Error('Sensible Restfundstelle ('+s.kind+'). Keine Ausgabe erzeugt.');
      }
      for(const [alias,variants] of nextOccurrences)this.occurrences.set(alias,variants);
      if(nextOccurrences.size){
        this.batches.delete(output);this.batches.set(output,nextOccurrences);
        if(this.batches.size>4)this.batches.delete(this.batches.keys().next().value!);
      }
      this.stats=counts;
      return output;
    }catch(e){
      this.associations=snapshot.associations;this.aliases=snapshot.aliases;
      this.serial=snapshot.serial;this.ipSerial=snapshot.ipSerial;this.networkMasks=snapshot.networkMasks;
      this.stats={};throw e;
    }
  }
  restore(source:string):string{
    if(source.length>MAX_OUTPUT)throw new Error('Text zu lang. Bitte in Abschnitte aufteilen.');
    const regex=this.aliasRegex();
    this.ambiguous=0;this.stats={};
    if(!regex)return source;
    const batch=this.batches.get(source);
    const totals=new Map<string,number>(),used=new Map<string,number>();
    for(const m of source.matchAll(regex)){const key=m[0].toLowerCase();totals.set(key,(totals.get(key)??0)+1);}
    const result=source.replace(regex,value=>{
      const key=value.toLowerCase(),entry=this.aliases.get(key);
      if(!entry||entry.variants.length===0)return value;
      this.stats[entry.kind]=(this.stats[entry.kind]??0)+1;
      const index=used.get(key)??0;used.set(key,index+1);
      const variants=batch?.get(key)??this.occurrences.get(key);
      if(entry.variants.length>1){
        if(!batch)this.ambiguous++;
        if(variants&&variants.length===totals.get(key))return variants[index]??entry.original;
      }
      return entry.original;
    });
    if(result.length>MAX_OUTPUT){this.stats={};throw new Error('Ausgabe zu groß.');}
    return result;
  }
}
