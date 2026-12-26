(() => {
  const contracts = [
    {id:1,ref:"CTR-2026-0018",name:"Annual supply agreement",customer:"BuildPro Group",type:"Supply Agreement",start:"2026-01-01",end:"2026-12-15",value:485000,notice:30,owner:"Lerato Molefe",status:"Active",notes:"Annual supply terms with volume-based pricing."},
    {id:2,ref:"CTR-2026-0017",name:"Managed support services",customer:"Metro Retail",type:"Service Agreement",start:"2025-12-01",end:"2026-11-28",value:216000,notice:30,owner:"David Smith",status:"Active",notes:"Monthly managed support and service desk."},
    {id:3,ref:"CTR-2026-0016",name:"Equipment maintenance plan",customer:"Kopano Trading",type:"Maintenance",start:"2026-03-01",end:"2027-02-28",value:96000,notice:60,owner:"Sarah Naidoo",status:"Active",notes:"Scheduled maintenance and call-out support."},
    {id:4,ref:"CTR-2026-0015",name:"Cloud platform subscription",customer:"Northstar Supplies",type:"Subscription",start:"2026-01-15",end:"2026-12-01",value:144000,notice:30,owner:"Michael Dube",status:"Active",notes:"Annual software subscription."},
    {id:5,ref:"CTR-2026-0014",name:"Preferred partner agreement",customer:"Apex Projects",type:"Partnership",start:"2026-01-01",end:"2026-10-31",value:320000,notice:45,owner:"Thandi Mokoena",status:"Expired",notes:"Partnership agreement awaiting renewal discussion."},
    {id:6,ref:"CTR-2026-0013",name:"Installation service contract",customer:"Urban Living",type:"Service Agreement",start:"2026-11-20",end:"2027-11-19",value:78000,notice:30,owner:"Peter Ndlovu",status:"Pending",notes:"Awaiting customer signature."},
    {id:7,ref:"CTR-2026-0012",name:"Consumables supply contract",customer:"Westline Stores",type:"Supply Agreement",start:"2026-02-01",end:"2027-01-31",value:185000,notice:60,owner:"Lerato Molefe",status:"Active",notes:"Quarterly price review."}
  ];
  const activities=[
    {icon:"✓",title:"Contract signed",detail:"Urban Living · Installation service contract",date:"Today, 11:20"},
    {icon:"↻",title:"Renewal reminder created",detail:"Metro Retail · Managed support services",date:"Yesterday"},
    {icon:"＋",title:"New agreement added",detail:"Westline Stores · Consumables supply contract",date:"12 Nov 2026"},
    {icon:"✎",title:"Contract details updated",detail:"Kopano Trading · Equipment maintenance plan",date:"10 Nov 2026"}
  ];
  let nextId=8,selectedId=null;
  const $=id=>document.getElementById(id);
  const esc=v=>String(v??"").replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
  const money=v=>"R"+Number(v||0).toLocaleString("en-ZA",{maximumFractionDigits:0});
  const today=new Date("2026-11-15T12:00:00");
  function daysTo(date){return Math.ceil((new Date(date+"T00:00:00")-today)/86400000)}
  function renewalLabel(c){
    const d=daysTo(c.end);
    if(c.status==="Expired"||d<0)return {text:"Overdue",cls:"renewal-overdue"};
    if(d<=30)return {text:d+" days",cls:"renewal-soon"};
    return {text:d+" days",cls:"renewal-later"};
  }
  function render(){
    const active=contracts.filter(c=>c.status==="Active");
    $("activeContracts").textContent=active.length;
    $("contractValue").textContent=money(active.reduce((n,c)=>n+c.value,0));
    $("renewalsDue").textContent=active.filter(c=>daysTo(c.end)>=0&&daysTo(c.end)<=30).length;
    $("expiredContracts").textContent=contracts.filter(c=>c.status==="Expired").length;
    $("pendingCount").textContent=contracts.filter(c=>c.status==="Pending").length;
    $("attentionCount").textContent=contracts.filter(c=>c.status==="Expired"||(c.status==="Active"&&daysTo(c.end)<=30)).length;
    renderTimeline();renderStatus();renderTable();renderActions();renderActivities();
  }
  function renderTimeline(){
    const windows=[{label:"Next 7 days",min:0,max:7},{label:"8–30 days",min:8,max:30},{label:"31–60 days",min:31,max:60},{label:"61–90 days",min:61,max:90}];
    const due=contracts.filter(c=>c.status==="Active");
    const counts=windows.map(w=>({label:w.label,count:due.filter(c=>daysTo(c.end)>=w.min&&daysTo(c.end)<=w.max).length}));
    const max=Math.max(...counts.map(x=>x.count),1);
    $("renewalTimeline").innerHTML=counts.map(x=>`<div class="timeline-row"><span class="timeline-label">${x.label}</span><div class="timeline-track"><div class="timeline-fill" style="width:${x.count/max*100}%"></div></div><b>${x.count}</b></div>`).join("");
  }
  function renderStatus(){
    const counts={Active:contracts.filter(c=>c.status==="Active").length,Pending:contracts.filter(c=>c.status==="Pending").length,Expired:contracts.filter(c=>c.status==="Expired").length};
    const total=contracts.length||1,a=counts.Active/total*100,p=counts.Pending/total*100;
    $("statusOverview").innerHTML=`<div class="donut" style="background:conic-gradient(#5d9d7d 0 ${a}%,#e2ad54 ${a}% ${a+p}%,#c77a77 ${a+p}% 100%)"><div class="donut-label"><strong>${contracts.length}</strong><small>Contracts</small></div></div><div class="status-legend"><div class="legend-row"><span><i class="dot active-dot"></i>Active</span><b>${counts.Active}</b></div><div class="legend-row"><span><i class="dot pending-dot"></i>Pending</span><b>${counts.Pending}</b></div><div class="legend-row"><span><i class="dot expired-dot"></i>Expired</span><b>${counts.Expired}</b></div></div>`;
  }
  function renderTable(){
    const q=$("searchInput").value.toLowerCase(),status=$("statusFilter").value,type=$("typeFilter").value;
    const rows=contracts.filter(c=>(!q||(c.name+" "+c.customer+" "+c.ref).toLowerCase().includes(q))&&(!status||c.status===status)&&(!type||c.type===type));
    $("contractTable").innerHTML=rows.length?rows.map(c=>{const r=renewalLabel(c);return `<tr><td><div class="contract-name">${esc(c.name)}</div><div class="contract-sub">${esc(c.ref)}</div></td><td>${esc(c.customer)}</td><td>${esc(c.type)}</td><td>${esc(c.start)}</td><td>${esc(c.end)}</td><td class="value-cell">${money(c.value)}</td><td><span class="renewal-tag ${r.cls}">${r.text}</span></td><td><span class="status status-${c.status.toLowerCase()}">${c.status}</span></td><td><button class="row-action" data-view="${c.id}">View</button></td></tr>`}).join(""):'<tr><td colspan="9"><div class="empty-state">No contracts match your filters.</div></td></tr>';
    $("tableCount").textContent=`Showing ${rows.length} of ${contracts.length} contracts`;
  }
  function renderActions(){
    const list=contracts.filter(c=>c.status==="Expired"||(c.status==="Active"&&daysTo(c.end)<=30)).sort((a,b)=>daysTo(a.end)-daysTo(b.end));
    $("actionList").innerHTML=list.length?list.map(c=>`<div class="action-item"><div class="action-mark">◷</div><div class="action-main"><strong>${esc(c.customer)} · ${esc(c.name)}</strong><small>${c.status==="Expired"?"Contract expired":"Ends "+esc(c.end)} · Owner: ${esc(c.owner||"Unassigned")}</small></div><button data-action="${c.id}">Review</button></div>`).join(""):'<div class="empty-state">No immediate renewal actions.</div>';
  }
  function renderActivities(){$("activityList").innerHTML=activities.map(a=>`<div class="activity-item"><div class="activity-mark">${a.icon}</div><div class="activity-main"><strong>${esc(a.title)}</strong><small>${esc(a.detail)}<br>${esc(a.date)}</small></div></div>`).join("")}
  function toast(msg){const t=$("toast");t.textContent=msg;t.classList.add("show");setTimeout(()=>t.classList.remove("show"),2400)}
  function open(id){$(id).classList.add("open");$(id).setAttribute("aria-hidden","false")}
  function close(id){$(id).classList.remove("open");$(id).setAttribute("aria-hidden","true")}
  function details(id){
    const c=contracts.find(x=>x.id===Number(id));if(!c)return;selectedId=c.id;
    $("detailTitle").textContent=c.name;$("detailSubtitle").textContent=c.ref+" · "+c.customer;
    $("detailContent").innerHTML=`<div class="detail-stats"><div class="detail-stat"><small>Contract value</small><strong>${money(c.value)}</strong></div><div class="detail-stat"><small>End date</small><strong>${esc(c.end)}</strong></div><div class="detail-stat"><small>Renewal notice</small><strong>${c.notice} days</strong></div></div><p class="detail-description"><b>Customer:</b> ${esc(c.customer)}<br><b>Contract type:</b> ${esc(c.type)}<br><b>Start date:</b> ${esc(c.start)}<br><b>End date:</b> ${esc(c.end)}<br><b>Contract owner:</b> ${esc(c.owner||"Unassigned")}<br><b>Status:</b> ${esc(c.status)}<br><b>Notes:</b> ${esc(c.notes||"No notes provided.")}</p>`;
    open("detailModal");
  }
  $("addContractBtn").addEventListener("click",()=>open("contractModal"));
  document.querySelectorAll("[data-close]").forEach(b=>b.addEventListener("click",()=>close(b.dataset.close)));
  ["contractModal","detailModal"].forEach(id=>$(id).addEventListener("click",e=>{if(e.target.id===id)close(id)}));
  $("contractForm").addEventListener("submit",e=>{
    e.preventDefault();const d=Object.fromEntries(new FormData(e.currentTarget).entries());
    if(d.end<d.start){toast("End date cannot be before start date.");return}
    const id=nextId++;contracts.unshift({id,ref:"CTR-2026-"+String(100+id).padStart(4,"0"),name:d.name,customer:d.customer,type:d.type,start:d.start,end:d.end,value:Number(d.value),notice:Number(d.notice)||0,owner:d.owner,status:"Pending",notes:d.notes});
    activities.unshift({icon:"＋",title:"New contract created",detail:d.customer+" · "+d.name,date:"Just now"});
    e.currentTarget.reset();close("contractModal");render();toast("Contract saved as pending signature.");
  });
  $("contractTable").addEventListener("click",e=>{const b=e.target.closest("[data-view]");if(b)details(b.dataset.view)});
  $("actionList").addEventListener("click",e=>{const b=e.target.closest("[data-action]");if(b)details(b.dataset.action)});
  $("renewContractBtn").addEventListener("click",()=>{
    const c=contracts.find(x=>x.id===selectedId);if(!c)return;
    c.status="Pending";activities.unshift({icon:"↻",title:"Contract flagged for renewal",detail:c.customer+" · "+c.name,date:"Just now"});
    close("detailModal");render();toast("Contract moved to pending renewal.");
  });
  ["searchInput","statusFilter","typeFilter"].forEach(id=>$(id).addEventListener(id==="searchInput"?"input":"change",renderTable));
  $("viewRenewalsBtn").addEventListener("click",()=>{$("statusFilter").value="";$("typeFilter").value="";$("searchInput").value="";renderTable();toast("Showing all contracts in the register.")});
  $("exportBtn").addEventListener("click",()=>{
    const headers=["Reference","Contract","Customer","Type","Start date","End date","Value","Renewal notice days","Owner","Status","Notes"];
    const data=[headers,...contracts.map(c=>[c.ref,c.name,c.customer,c.type,c.start,c.end,c.value,c.notice,c.owner,c.status,c.notes])];
    const csv=data.map(r=>r.map(v=>'"'+String(v??"").replace(/"/g,'""')+'"').join(",")).join("\r\n");
    const blob=new Blob([csv],{type:"text/csv;charset=utf-8;"}),url=URL.createObjectURL(blob),a=document.createElement("a");a.href=url;a.download="crm-contracts-renewals.csv";a.click();URL.revokeObjectURL(url);toast("Contract register exported.");
  });
  render();
})();