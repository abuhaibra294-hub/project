/**
 * Dera Al Miyah photo analysis backend for a Vercel Node Function.
 * Enable only on a server-side deployment with OPENAI_API_KEY and AI_ANALYSIS_ENABLED=true.
 * Do NOT put an API key in the frontend or commit .env files.
 */
const MODEL = process.env.OPENAI_MODEL || 'gpt-4.1-mini';
const ALLOWED_SERVICES = ['كشف تسربات المياه','عزل خزانات المياه بالإيبوكسي','تنظيف خزانات المياه','استشارة فنية لتحديد الخدمة'];
const ALLOWED_SYMPTOMS = ['watermarks','leak','cracks','dirty','unknown'];
const ALLOWED_LOCATIONS = ['الحائط','السقف','قرب المواسير','داخل الخزان','خارج الخزان','قرب الكهرباء','غير معروف'];
const ALLOWED_TIMING = ['','من ساعات','من أيام','من أسابيع','من شهور'];
const ALLOWED_SIGNS = ['فاتورة مرتفعة','تساقط دهان','تشققات','رواسب','رائحة غريبة'];
const BUCKET_MS = 60 * 60 * 1000;
const MAX_REQUESTS = 6;
const buckets = new Map(); // best-effort limit for a warm instance; add distributed rate limiting before public launch.
const json = (data,status=200, extra={}) => new Response(JSON.stringify(data),{
  status,headers:{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store','X-Content-Type-Options':'nosniff',...extra}
});
const schema = {
  type:'object',additionalProperties:false,
  properties:{
    observations:{type:'array',items:{type:'string'}},
    explanation:{type:'string'},
    service:{type:'string',enum:ALLOWED_SERVICES},
    next_steps:{type:'array',items:{type:'string'}},
    uncertainty:{type:'string'},
    safety_advice:{type:'string'}
  },
  required:['observations','explanation','service','next_steps','uncertainty','safety_advice']
};
function normalizePayload(raw){
  if(!raw || typeof raw!=='object' || raw.consent!==true) return null;
  const symptom=String(raw.symptom || ''), location=String(raw.location || ''), timing=String(raw.timing || '');
  const signs=Array.isArray(raw.signs)?raw.signs:[];
  if(!ALLOWED_SYMPTOMS.includes(symptom) || !ALLOWED_LOCATIONS.includes(location) || !ALLOWED_TIMING.includes(timing) || signs.length>5 || signs.some(s=>!ALLOWED_SIGNS.includes(s))) return null;
  const details=typeof raw.details==='string'?raw.details.slice(0,650):'';
  if(typeof raw.image!=='string' || !/^data:image\/jpeg;base64,[A-Za-z0-9+/=]+$/.test(raw.image)) return null;
  if(raw.image.length>2_500_000 || raw.image.length<150) return null;
  return {symptom,location,timing,signs,details,image:raw.image};
}
async function boundedJson(request){
  const limit=3_000_000;
  const claimed=Number(request.headers.get('content-length'));
  if(claimed>limit) throw new Error('too_large');
  const reader=request.body?.getReader();
  if(!reader) throw new Error('bad_request');
  let size=0;const chunks=[];
  while(true){const {done,value}=await reader.read(); if(done) break;
    size+=value.byteLength;
    if(size>limit){await reader.cancel(); throw new Error('too_large');}
    chunks.push(value);
  }
  const bytes=new Uint8Array(size);let at=0;for(const c of chunks){bytes.set(c,at);at+=c.length;}
  return JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes));
}
function extractOutput(response){
  const items=response?.output||[];
  const texts=items.flatMap(item=>item?.content||[]).filter(x=>x?.type==='output_text').map(x=>x.text).filter(Boolean);
  if(!texts.length || response?.status!=='completed') throw new Error('missing_output');
  const data=JSON.parse(texts.join('\n'));
  if(!ALLOWED_SERVICES.includes(data.service) || !Array.isArray(data.observations) || !Array.isArray(data.next_steps) || !data.explanation || !data.uncertainty) throw new Error('invalid_output');
  return {
    service:data.service,
    observations:data.observations.slice(0,4).map(String).map(s=>s.slice(0,230)),
    explanation:String(data.explanation).slice(0,520),
    next_steps:data.next_steps.slice(0,4).map(String).map(s=>s.slice(0,230)),
    uncertainty:String(data.uncertainty).slice(0,380),
    safety_advice:String(data.safety_advice||'').slice(0,380)
  };
}
export async function handleRequest(request) {
    if(request.method==='GET') return json({enabled:process.env.AI_ANALYSIS_ENABLED==='true' && Boolean(process.env.OPENAI_API_KEY)});
    if(request.method!=='POST') return json({error:'method_not_allowed'},405,{Allow:'GET, POST'});
    // Only accept browsers from this site's origin. Add distributed rate limits and bot control for wider release.
    const origin=request.headers.get('origin');
    if(origin && origin!==new URL(request.url).origin) return json({error:'origin_not_allowed'},403);
    if(process.env.AI_ANALYSIS_ENABLED!=='true' || !process.env.OPENAI_API_KEY) return json({error:'ai_not_enabled'},503);
    if(!(request.headers.get('content-type')||'').includes('application/json')) return json({error:'invalid_content_type'},415);
    const ip=(request.headers.get('x-forwarded-for')||'unknown').split(',')[0].trim().slice(0,70);
    const now=Date.now();
    for(const [k,v] of buckets) if(now-v.start>BUCKET_MS) buckets.delete(k);
    const bucket=buckets.get(ip)||{start:now,count:0};
    if(now-bucket.start>BUCKET_MS){bucket.start=now;bucket.count=0;}
    bucket.count++;buckets.set(ip,bucket);
    if(bucket.count>MAX_REQUESTS) return json({error:'rate_limit'},429,{'Retry-After':'3600'});
    let user;
    try{ user=normalizePayload(await boundedJson(request)); }
    catch(err){return json({error:err.message==='too_large'?'image_too_large':'invalid_request'},err.message==='too_large'?413:400);}
    if(!user) return json({error:'invalid_input'},400);
    const description = [
      `نوع العلامة: ${user.symptom}`,
      `مكان المشكلة: ${user.location}`,
      `مدة ظهورها: ${user.timing||'غير معروف'}`,
      `علامات إضافية: ${user.signs.join('، ')||'لا يوجد'}`,
      `وصف العميل: ${user.details||'لم يُذكر'}`
    ].join('\n');
    const prompt = `أنت مساعد توجيه أولي لعميل شركة درع المياه في الرياض في ثلاث خدمات فقط: كشف تسربات المياه، عزل خزانات المياه بالإيبوكسي، تنظيف خزانات المياه. افحص الصورة والإجابات بحذر. صف فقط ما يظهر في الصورة بوضوح، وميّزه عن معلومات العميل. لا تدّعِ رؤية تسرب مخفي داخل الأنابيب، ولا تقدّر سعرًا أو ضمانًا أو نسب ثقة أو شهادة جودة. إن كانت الصورة غامضة أو لا توجد دلائل كافية، اقترح استشارة فنية لتحديد الخدمة. ترشيح الإيبوكسي يحتاج معاينة لتحديد نوع الخزان ومادة ملائمة لمياه الشرب إن كانت مياه شرب. التشققات لا تستلزم إيبوكسي تلقائيًا. قدّم ملاحظات قصيرة وسبب الترشيح وخطوات آمنة. لا تقترح دخول الخزان أو إصلاحًا ذاتيًا قرب كهرباء/مياه مضغوطة. عند وجود خطر كهرباء أو تغيّر مقلق بمياه الشرب، انصح بتجنب الخطر واستخدام فني متخصص. وضّح دائمًا أن النتيجة مبدئية ولا تغني عن معاينة الفني. أجب بالعربية السعودية الواضحة ضمن JSON schema فقط.\n\nبيانات العميل:\n${description}`;
    try{
      const ctrl=new AbortController(); const timeout=setTimeout(()=>ctrl.abort(),22000);
      let upstream;
      try{upstream=await fetch('https://api.openai.com/v1/responses',{
        method:'POST',headers:{Authorization:`Bearer ${process.env.OPENAI_API_KEY}`,'Content-Type':'application/json'},
        body:JSON.stringify({model:MODEL,store:false,max_output_tokens:800,
          input:[{role:'user',content:[{type:'input_text',text:prompt},{type:'input_image',image_url:user.image,detail:'auto'}]}],
          text:{format:{type:'json_schema',name:'water_service_assessment',schema,strict:true}}}),signal:ctrl.signal
      });}finally{clearTimeout(timeout);}
      if(!upstream.ok)return json({error:'analysis_unavailable'},503);
      const response=await upstream.json();
      const output=extractOutput(response);
      if(user.location==='قرب الكهرباء') output.safety_advice='لو فيه مياه قرب تمديدات أو أجهزة كهربائية، ابتعد عنها ولا تلمسها، واستعن بمختص كهرباء وفني عند الضرورة.';
      return json(output);
    }catch(_){return json({error:'analysis_unavailable'},503);}
}

/** Standard Vercel Node.js Function entrypoint; accepts a parsed JSON body. */
export default async function handler(req, res) {
  try {
    const headers = new Headers();
    for (const [key, value] of Object.entries(req.headers || {})) {
      if (value != null) headers.set(key, Array.isArray(value) ? value.join(', ') : String(value));
    }
    const host = headers.get('host') || 'localhost';
    const path = String(req.url || '/api/analyze');
    const url = new URL(path, `https://${host}`);
    let textBody;
    if (req.method !== 'GET') {
      if (typeof req.body === 'string') textBody = req.body;
      else if (req.body != null) textBody = JSON.stringify(req.body);
      else {
        const chunks = [];let received=0;
        for await (const chunk of req) {
          const bytes=typeof chunk==='string'?Buffer.from(chunk):chunk;
          received+=bytes.length;
          if(received>3_000_000) {
            res.status(413).json({error:'image_too_large'});
            return;
          }
          chunks.push(bytes);
        }
        textBody = Buffer.concat(chunks).toString('utf8');
      }
      if(Buffer.byteLength(textBody)>3_000_000){res.status(413).json({error:'image_too_large'});return;}
    }
    const request = new Request(url, {method:req.method||'GET',headers, ...(textBody!=null?{body:textBody}:{})});
    const result = await handleRequest(request);
    res.status(result.status);
    for (const [name,value] of result.headers) res.setHeader(name,value);
    res.send(await result.text());
  } catch (_) {
    res.status(400).json({error:'invalid_request'});
  }
}
