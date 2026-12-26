(() => {
  const $=id=>document.getElementById(id);
  const storageKey="backoffice-crm-settings-demo";
  const defaults={};
  document.querySelectorAll("[data-setting]").forEach(el=>{
    defaults[el.dataset.setting]=el.type==="checkbox"?el.checked:el.value;
  });
  function toast(message){const t=$("toast");t.textContent=message;t.classList.add("show");setTimeout(()=>t.classList.remove("show"),2300)}
  function markChanged(){$("saveStatus").textContent="Unsaved changes";}
  function activate(section){
    document.querySelectorAll(".nav-link").forEach(b=>b.classList.toggle("active",b.dataset.section===section));
    document.querySelectorAll(".settings-section").forEach(s=>s.classList.toggle("active",s.id==="section-"+section));
  }
  document.querySelectorAll(".nav-link").forEach(b=>b.addEventListener("click",()=>activate(b.dataset.section)));
  document.querySelectorAll("[data-setting]").forEach(el=>el.addEventListener("input",markChanged));
  function currentSettings(){
    const data={};
    document.querySelectorAll("[data-setting]").forEach(el=>data[el.dataset.setting]=el.type==="checkbox"?el.checked:el.value);
    return data;
  }
  function applySettings(data){
    document.querySelectorAll("[data-setting]").forEach(el=>{
      if(!(el.dataset.setting in data))return;
      if(el.type==="checkbox")el.checked=Boolean(data[el.dataset.setting]);
      else el.value=data[el.dataset.setting];
    });
  }
  try{
    const saved=JSON.parse(localStorage.getItem(storageKey)||"null");
    if(saved){applySettings(saved);$("saveStatus").textContent="Saved on this device";}
  }catch(e){}
  $("saveAllBtn").addEventListener("click",()=>{
    try{localStorage.setItem(storageKey,JSON.stringify(currentSettings()));$("saveStatus").textContent="All changes saved";toast("CRM settings saved on this device.");}
    catch(e){toast("Unable to save settings in this browser.");}
  });
  document.querySelectorAll("[data-integration]").forEach(b=>b.addEventListener("click",()=>toast(b.dataset.integration+" configuration requires API integration.")));
})();