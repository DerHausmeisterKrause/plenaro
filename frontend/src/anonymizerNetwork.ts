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
export function newMask(bits:number):bigint{
  const bytes=new Uint8Array(bits/8);crypto.getRandomValues(bytes);
  // Flip the leading bit so no non-default network retains its prefix.
  bytes[0]|=128;
  return bytes.reduce((n,x)=>(n<<8n)|BigInt(x),0n);
}
export function transformAddress(value:string,mask:bigint):string{
  const [ip,p]=value.split('/'),{bits,number}=addressNumber(ip);
  const transformed=number^mask;
  if(p===undefined)return formatAddress(transformed,bits);
  const prefix=Number(p);
  return formatAddress(networkBase(transformed,bits,prefix),bits)+'/'+prefix;
}
