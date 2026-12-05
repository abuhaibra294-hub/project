/* Dera Al Miyah site preview */
(()=>{
 const $=id=>document.getElementById(id);
 const menu=$('menu-toggle'),nav=$('mobile-nav');
 if(menu&&nav){menu.addEventListener('click',()=>{const open=nav.classList.toggle('open');menu.setAttribute('aria-expanded',String(open));menu.setAttribute('aria-label',open?'إغلاق القائمة':'فتح القائمة')});nav.querySelectorAll('a').forEach(a=>a.addEventListener('click',()=>{nav.classList.remove('open');menu.setAttribute('aria-expanded','false')}));document.addEventListener('keydown',e=>{if(e.key==='Escape'){nav.classList.remove('open');menu.setAttribute('aria-expanded','false')}})}
 document.querySelectorAll('[data-year]').forEach(el=>el.textContent=new Date().getFullYear());
 const form=$('request-form');
 if(form){const service=$('customer-service');const pre=new URLSearchParams(location.search).get('service');if(pre && Array.from(service.options).some(o=>o.value===pre))service.value=pre;
 document.querySelectorAll('[data-service]').forEach(x=>x.addEventListener('click',()=>{service.value=x.dataset.service;document.getElementById('request').scrollIntoView({behavior:'smooth',block:'start'});}));
 form.addEventListener('submit',e=>{e.preventDefault();if(!form.reportValidity())return;
 const get=id=>($(id)?.value??'').trim();
 const msg=['السلام عليكم، أرغب في طلب خدمة من درع المياه.','',`نوع الخدمة: ${get('customer-service')}`,`الحي: ${get('customer-district')}`,get('customer-property')?`نوع العقار: ${get('customer-property')}`:'',get('customer-tank')?`نوع الخزان: ${get('customer-tank')}`:'',get('customer-size')?`سعة الخزان (تقريبية): ${get('customer-size')}`:'',get('customer-name')?`الاسم: ${get('customer-name')}`:'',get('customer-time')?`الوقت المناسب للتواصل: ${get('customer-time')}`:'',get('customer-details')?`تفاصيل الحالة: ${get('customer-details')}`:'','', 'أتمنى تأكيد توفر الفريق وموعد المعاينة والتكلفة المتوقعة.'].filter(Boolean).join('\n');
 const url='https://wa.me/966544866929?text='+encodeURIComponent(msg);
 const nw=window.open(url,'_blank','noopener,noreferrer');if(!nw)window.location.assign(url);
 });}
})();
