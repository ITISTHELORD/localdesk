self.addEventListener('install',()=>self.skipWaiting());
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));
self.addEventListener('push',e=>e.waitUntil(self.registration.showNotification('LocalDesk',{body:e.data?e.data.text():'Check the workspace',icon:'/icon.png',tag:'localdesk-'+Date.now()})));
self.addEventListener('notificationclick',e=>{e.notification.close();e.waitUntil((async()=>{const tabs=await self.clients.matchAll({type:'window',includeUncontrolled:true});if(tabs.length){await tabs[0].focus();tabs[0].postMessage('refresh');}else await self.clients.openWindow('/');})());});
