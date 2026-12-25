(() => {
  const members = [
    {id:1,code:"LOY-000184",name:"Thandi Mokoena",email:"thandi.m@example.com",phone:"082 555 0198",tier:"Gold",points:4850,spend:28450,last:"Today",status:"Active",store:"Store 001"},
    {id:2,code:"LOY-000183",name:"Michael Dube",email:"m.dube@example.com",phone:"083 220 1844",tier:"Silver",points:2180,spend:14780,last:"Yesterday",status:"Active",store:"Store 002"},
    {id:3,code:"LOY-000182",name:"Sarah Naidoo",email:"sarah.n@example.com",phone:"071 450 6721",tier:"Platinum",points:12640,spend:82400,last:"Today",status:"Active",store:"Store 001"},
    {id:4,code:"LOY-000181",name:"Peter Ndlovu",email:"peter.n@example.com",phone:"079 116 0920",tier:"Bronze",points:640,spend:3920,last:"18 Oct 2026",status:"Inactive",store:"Store 003"},
    {id:5,code:"LOY-000180",name:"Nomsa Khumalo",email:"nomsa.k@example.com",phone:"078 333 7811",tier:"Gold",points:5620,spend:36100,last:"10 Nov 2026",status:"Active",store:"Store 002"},
    {id:6,code:"LOY-000179",name:"David Smith",email:"d.smith@example.com",phone:"072 810 3312",tier:"Silver",points:1740,spend:11800,last:"08 Nov 2026",status:"Active",store:"Store 001"},
    {id:7,code:"LOY-000178",name:"Lerato Molefe",email:"lerato.m@example.com",phone:"084 770 2210",tier:"Bronze",points:390,spend:2450,last:"02 Sep 2026",status:"Suspended",store:"Store 003"}
  ];
  const rewards = [
    {name:"R50 shopping voucher",points:500,type:"Discount voucher",availability:"All members",icon:"R"},
    {name:"Free delivery",points:750,type:"Special offer",availability:"All members",icon:"↗"},
    {name:"R150 shopping voucher",points:1500,type:"Discount voucher",availability:"Gold and Platinum",icon:"R"},
    {name:"Premium gift hamper",points:5000,type:"Free product",availability:"Platinum only",icon:"✦"}
  ];
  const transactions = [
    {name:"Thandi Mokoena",desc:"Purchase · Invoice INV-10482",date:"Today, 10:42",value:"+125 pts",kind:"earned"},
    {name:"Michael Dube",desc:"R50 voucher redemption",date:"Today, 09:18",value:"−500 pts",kind:"redeemed"},
    {name:"Sarah Naidoo",desc:"Purchase · Invoice INV-10476",date:"Yesterday",value:"+340 pts",kind:"earned"},
    {name:"Nomsa Khumalo",desc:"Purchase · Invoice INV-10451",date:"Yesterday",value:"+210 pts",kind:"earned"}
  ];
  let nextMemberId=8, selectedMemberId=null;
  const $=id=>document.getElementById(id);
  const esc=v=>String(v??"").replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
  const money=v=>"R"+Number(v||0).toLocaleString("en-ZA",{maximumFractionDigits:0});
  function render(){
    $("totalMembers").textContent=members.length.toLocaleString();
    $("pointsIssued").textContent="248,650";
    $("pointsRedeemed").textContent="86,420";
    $("rewardsLiability").textContent="R16,223";
    $("activeMemberCount").textContent=members.filter(m=>m.status==="Active").length;
    $("expiringCount").textContent=2;
    renderTiers();renderChart();renderMembers();renderRewards();renderTransactions();
  }
  function renderTiers(){
    const counts=["Bronze","Silver","Gold","Platinum"].map(t=>({tier:t,count:members.filter(m=>m.tier===t).length}));
    const max=Math.max(...counts.map(x=>x.count),1);
    $("tierOverview").innerHTML=counts.map(x=>`<div class="tier-row"><span>${x.tier}</span><div class="bar-track"><div class="bar-fill tier-${x.tier.toLowerCase()}" style="width:${x.count/max*100}%"></div></div><b>${x.count}</b></div>`).join("");
  }
  function renderChart(){
    const data=[["Jun",62,34],["Jul",75,42],["Aug",68,38],["Sep",86,50],["Oct",78,46],["Nov",94,58]];
    $("activityChart").innerHTML=data.map(([m,a,b])=>`<div class="month-group"><div class="month-bars"><i class="issued" style="height:${a}%"></i><i class="redeemed" style="height:${b}%"></i></div><small>${m}</small></div>`).join("");
  }
  function renderMembers(){
    const q=$("searchInput").value.toLowerCase(),tier=$("tierFilter").value,status=$("statusFilter").value;
    const rows=members.filter(m=>(!q||(m.name+" "+m.code+" "+m.email+" "+m.phone).toLowerCase().includes(q))&&(!tier||m.tier===tier)&&(!status||m.status===status));
    $("memberTable").innerHTML=rows.length?rows.map(m=>`<tr><td><div class="member-name">${esc(m.name)}</div><div class="member-sub">${esc(m.email||m.phone||"No contact details")}</div></td><td>${esc(m.code)}</td><td><span class="tier tier-${m.tier}">${m.tier}</span></td><td class="points">${m.points.toLocaleString()} pts</td><td>${money(m.spend)}</td><td>${esc(m.last)}</td><td><span class="member-status ${m.status}">${m.status}</span></td><td><button class="row-action" data-member="${m.id}">View</button></td></tr>`).join(""):'<tr><td colspan="8"><div class="empty-state">No members match your filters.</div></td></tr>';
    $("memberCount").textContent=`Showing ${rows.length} of ${members.length} members`;
  }
  function renderRewards(){
    $("rewardList").innerHTML=rewards.map(r=>`<div class="reward-item"><div class="reward-icon">${esc(r.icon)}</div><div class="reward-main"><strong>${esc(r.name)}</strong><small>${esc(r.type)} · ${esc(r.availability)}</small></div><span class="reward-points">${r.points.toLocaleString()} pts</span></div>`).join("");
  }
  function renderTransactions(){
    $("transactionList").innerHTML=transactions.map(t=>`<div class="transaction-item"><div class="transaction-icon">${t.kind==="earned"?"＋":"−"}</div><div class="transaction-main"><strong>${esc(t.name)}</strong><small>${esc(t.desc)} · ${esc(t.date)}</small></div><span class="transaction-value ${t.kind}">${esc(t.value)}</span></div>`).join("");
  }
  function toast(msg){const t=$("toast");t.textContent=msg;t.classList.add("show");setTimeout(()=>t.classList.remove("show"),2400)}
  function open(id){$(id).classList.add("open");$(id).setAttribute("aria-hidden","false")}
  function close(id){$(id).classList.remove("open");$(id).setAttribute("aria-hidden","true")}
  function memberDetails(id){
    const m=members.find(x=>x.id===Number(id));if(!m)return;selectedMemberId=m.id;
    $("detailTitle").textContent=m.name;$("detailSubtitle").textContent=m.code+" · "+m.tier+" member";
    $("detailContent").innerHTML=`<div class="detail-stats"><div class="detail-stat"><small>Points balance</small><strong>${m.points.toLocaleString()}</strong></div><div class="detail-stat"><small>Lifetime spend</small><strong>${money(m.spend)}</strong></div><div class="detail-stat"><small>Membership tier</small><strong>${esc(m.tier)}</strong></div></div><p class="detail-description"><b>Email:</b> ${esc(m.email||"Not provided")}<br><b>Mobile:</b> ${esc(m.phone||"Not provided")}<br><b>Home store:</b> ${esc(m.store||"Not assigned")}<br><b>Last activity:</b> ${esc(m.last)}<br><b>Status:</b> ${esc(m.status)}</p>`;
    open("detailModal");
  }
  $("addMemberBtn").addEventListener("click",()=>open("memberModal"));
  $("addRewardBtn").addEventListener("click",()=>open("rewardModal"));
  document.querySelectorAll("[data-close]").forEach(b=>b.addEventListener("click",()=>close(b.dataset.close)));
  ["memberModal","rewardModal","detailModal"].forEach(id=>$(id).addEventListener("click",e=>{if(e.target.id===id)close(id)}));
  $("memberForm").addEventListener("submit",e=>{
    e.preventDefault();const d=Object.fromEntries(new FormData(e.currentTarget).entries()),id=nextMemberId++;
    members.unshift({id,code:"LOY-"+String(1000+id).padStart(6,"0"),name:d.name,email:d.email,phone:d.phone,tier:d.tier,points:Number(d.points)||0,spend:0,last:"Just registered",status:"Active",store:d.store});
    e.currentTarget.reset();close("memberModal");render();toast("Loyalty member added.");
  });
  $("rewardForm").addEventListener("submit",e=>{
    e.preventDefault();const d=Object.fromEntries(new FormData(e.currentTarget).entries());
    rewards.unshift({name:d.name,points:Number(d.points),type:d.type,availability:d.availability,icon:"✦"});
    e.currentTarget.reset();close("rewardModal");renderRewards();toast("Reward added to the programme.");
  });
  ["searchInput","tierFilter","statusFilter"].forEach(id=>$(id).addEventListener(id==="searchInput"?"input":"change",renderMembers));
  $("memberTable").addEventListener("click",e=>{const b=e.target.closest("[data-member]");if(b)memberDetails(b.dataset.member)});
  $("adjustPointsBtn").addEventListener("click",()=>{
    const m=members.find(x=>x.id===selectedMemberId);if(!m)return;
    const raw=prompt("Enter points adjustment (use a minus sign to deduct):","100");
    if(raw===null)return;const amount=Number(raw);
    if(!Number.isInteger(amount)||amount===0||m.points+amount<0){toast("Enter a valid adjustment. Balance cannot be negative.");return}
    m.points+=amount;transactions.unshift({name:m.name,desc:"Manual points adjustment",date:"Just now",value:(amount>0?"+":"")+amount+" pts",kind:amount>0?"earned":"redeemed"});
    render();memberDetails(m.id);toast("Points balance updated.");
  });
  $("editProgrammeBtn").addEventListener("click",()=>toast("Programme settings are a sample preview and are not connected to the API."));
  $("viewTransactionsBtn").addEventListener("click",()=>toast("Showing the latest points transactions."));
  $("exportBtn").addEventListener("click",()=>{
    const headers=["Member ID","Name","Email","Mobile","Tier","Points balance","Lifetime spend","Last activity","Status","Store"];
    const data=[headers,...members.map(m=>[m.code,m.name,m.email,m.phone,m.tier,m.points,m.spend,m.last,m.status,m.store])];
    const csv=data.map(r=>r.map(v=>'"'+String(v??"").replace(/"/g,'""')+'"').join(",")).join("\r\n");
    const blob=new Blob([csv],{type:"text/csv;charset=utf-8;"}),url=URL.createObjectURL(blob),a=document.createElement("a");a.href=url;a.download="crm-loyalty-members.csv";a.click();URL.revokeObjectURL(url);toast("Member register exported.");
  });
  render();
})();