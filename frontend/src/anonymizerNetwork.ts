// Prefix-preserving synthetic addresses. Never use these as real endpoints.
export function addressNumber(value:string):{bits:number;number:bigint}{
  const raw=value.split('%')[0];
  if(!raw.includes(':')){
    return {bits:32,number:raw.split('.').reduce((n,x)=>(n<<8n)|BigInt(Number(x)),0n)};
  }
  const normalized=new URL('http://['+raw+']/').hostname.slice(1,-1);
  const halves=normalized.split('::');
  const left=halves[0]?halves[0].split(':'):[],right=halves.length===2&&halves[1]?halves[1].split(':'):[];
  const parts=halves.length===2?[...left,...Array(8-left.length-right.length).fill('0'),...right]:left;
  return {bits:128,number:parts.reduce((n,x)=>(n<<16n)|BigInt('0x'+x),0n)};
}
export function formatAddress(number:bigint,bits:number):string{
  const step=bits===32?8:16,parts:string[]=[];
  for(let i=bits-step;i>=0;i-=step)
    parts.push(((number>>BigInt(i))&((1n<<BigInt(step))-1n)).toString(bits===32?10:16));
  return parts.join(bits===32?'.':':');
}
export function networkBase(number:bigint,bits:number,prefix:number):bigint{
  const host=BigInt(bits-prefix);return (number>>host)<<host;
}
export function canonicalNetwork(value:string):string{
  const [ip,p]=value.split('/'),prefix=Number(p),{bits,number}=addressNumber(ip);
  return formatAddress(networkBase(number,bits,prefix),bits)+'/'+prefix;
}
// A random binary prefix permutation, not a single reversible XOR mask.
// A known original/alias pair does not reveal the permutation of unrelated
// prefixes. The topology itself is intentionally preserved.
export class PrefixMapper {
  private branches:Map<bigint,boolean>;
  private random=new Uint8Array(256);
  private cursor=2048;
  constructor(branches?:Map<bigint,boolean>){this.branches=branches?new Map(branches):new Map();}
  clone(){return new PrefixMapper(this.branches);}
  private bit(prefix:bigint):boolean{
    if(prefix===1n)return true; // flip the leading bit
    const old=this.branches.get(prefix);
    if(old!==undefined)return old;
    if(this.cursor>=2048){crypto.getRandomValues(this.random);this.cursor=0;}
    const v=(this.random[this.cursor>>3]&(1<<(this.cursor&7)))!==0;
    this.cursor++;this.branches.set(prefix,v);return v;
  }
  transform(value:string):string{
    const [ip,p]=value.split('/'),{bits,number}=addressNumber(ip);
    const length=p===undefined?bits:Number(p);
    let prefix=1n,result=0n;
    for(let i=0;i<length;i++){
      const bit=(number>>BigInt(bits-i-1))&1n;
      result=(result<<1n)|(bit^(this.bit(prefix)?1n:0n));
      prefix=(prefix<<1n)|bit;
    }
    result<<=BigInt(bits-length);
    const formatted=formatAddress(result,bits);
    return p===undefined?formatted:formatted+'/'+length;
  }
}
