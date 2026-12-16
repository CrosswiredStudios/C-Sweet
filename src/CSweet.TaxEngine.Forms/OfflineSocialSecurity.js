// W-2 recipients are private and shared by the care and payroll interviews.
// Drop the answers as soon as neither review needs them.
function wageRecipients(box,base,put,money,changed) {
  const active=new Set(), fields=[];
  box.hidden=true;
  if(base.joint) {
    const group=put(box,"fieldset","");
    put(group,"legend","Who received each W-2?");
    base.jobs.forEach(([wages],i)=>{
      const field=put(put(group,"label","W-2 "+(i+1)+" · box 1 "+money(wages)),"select","");
      field.id="wageOwner"+i;
      field.autocomplete="off";
      for(const [k,v] of [["","Choose recipient"],["primary","You"],["spouse","Spouse"]])
        put(field,"option",v).value=k;
      fields.push(field);
    });
    box.addEventListener("input",changed);
  }
  return {
    use(key,enabled) {
      if(enabled) active.add(key);
      else active.delete(key);
      box.hidden=!base.joint || !active.size;
      if(box.hidden) for(const field of fields) field.value="";
    },
    read:()=>base.joint?fields.map(field=>field.value):base.jobs.map(()=>"primary")
  };
}

const SocialSecurity=(()=>{
  const dollars=cents=>Math.round(cents/100);
  function parse(amount,index) {
    if(typeof amount!=="string" || !/^(0|[1-9]\d{0,6})(\.\d{1,2})?$/.test(amount))
      throw Error("W-2 "+(index+1)+" · Enter boxes 3, 4 and 7 to the cent. Use 0 for a blank box.");
    const [whole,fraction=""]=amount.split(".");
    return Number(whole)*100+Number(fraction.padEnd(2,"0"));
  }
  function limits(data) {
    const policy=data.assembly.socialSecurity;
    const base=data.socialWageCap*100;
    if(data.business || policy?.method!=="w2-excess-v1" || !Number.isSafeInteger(base) || base<=0 ||
       !Number.isSafeInteger(policy.employeeBps) || policy.employeeBps<=0 || policy.employeeBps>=10000)
      throw Error("Check this year's Social Security rules. Get a new kit.");
    const tax=wages=>Math.round(wages*policy.employeeBps/10000);
    return {base,tax,cap:tax(base)};
  }
  function calculate(data,owners,rows) {
    const {base,tax,cap}=limits(data);
    if(!Array.isArray(rows) || rows.length<2 || rows.length!==data.jobs.length ||
       !Array.isArray(owners) || owners.length!==rows.length)
      throw Error("Review every W-2 once, in source order.");
    const people={primary:new Map()};
    if(data.joint) people.spouse=new Map();
    for(let i=0;i<rows.length;i++) {
      const person=owners[i], row=rows[i];
      if(!Object.hasOwn(people,person) || typeof person!=="string")
        throw Error("Choose the recipient of W-2 "+(i+1)+".");
      // The employer group is the index of the first W-2 for this employer.
      // Never accept chains or a reference to a future or missing row.
      const key=row?.employer;
      if(!Number.isInteger(key) || key<0 || key>i || rows[key]?.employer!==key)
        throw Error("W-2 "+(i+1)+" · Choose a new employer or its first W-2.");
      const jobs=people[person];
      const group=jobs.get(key)||{wages:0,withheld:0};
      group.wages+=parse(row.wages,i)+parse(row.tips,i);
      group.withheld+=parse(row.withheld,i);
      jobs.set(key,group);
    }
    const summaries=[];
    let total=0;
    for(const [owner,jobs] of Object.entries(people)) {
      let wages=0,withheld=0;
      for(const [employer,group] of jobs) {
        if(group.wages>base || group.withheld>cap || group.withheld>tax(group.wages))
          throw Error("Check W-2 "+(employer+1)+" and any other statements from that employer. Review excess or rounding with payroll separately before claiming this credit.");
        wages+=group.wages;
        withheld+=group.withheld;
      }
      const se=data.lines["SE-"+owner];
      if(se && se["6"]!==undefined && se["8a"]!==dollars(wages))
        throw Error("Schedule SE for "+(owner==="primary"?"you":"your spouse")+" disagrees with boxes 3 and 7. Correct the W-2 recipients or the wage total in TaxPrep and regenerate the kit.");
      if(withheld>cap && wages<=base)
        throw Error("Review payroll rounding separately. Covered wages do not exceed the wage base.");
      const excess=jobs.size>1 && wages>base ? Math.max(0,withheld-cap) : 0;
      total+=excess;
      summaries.push({owner,wages,withheld,excess,employers:jobs.size});
    }
    return {summaries,credit:dollars(total)};
  }

  function apply(data,result) {
    const prior=data.lines.S3, f=data.lines["1040"], extension=prior?.["10"]??0;
    if(data.business || prior?.["11"]!==undefined || (prior?.["15"]??0)!==extension ||
       (f["31"]??0)!==extension || !Number.isSafeInteger(result.credit) || result.credit<0)
      throw Error("Start from the original extension payment and review the Social Security credit only once.");
    if(!result.credit) return data;
    const next={...f,"31":extension+result.credit};
    const lines={...data.lines,"1040":next,S3:{...prior,"11":result.credit,"15":next["31"]}};
    HouseholdTax.settleFederal(next);
    const template=data.originals.S3||data.supplemental.S3;
    if(!template) throw Error("Schedule 3 is missing. Get a new kit.");
    return {...data,lines,originals:{...data.originals,S3:template}};
  }

  function mount(box,base,put,money,recipients,changed) {
    const {cap}=limits(base);
    put(box,"h3","Social Security withholding · Multiple W-2s");
    put(box,"p","Check box 4 separately for each person. If one person has more than "+money(cap/100)+" withheld across employers, review the excess before choosing a refund or making a payment. Keep employer IDs offline.");
    const label=put(box,"label","Calculate the credit from my W-2s.");
    const use=put(label,"input","");
    use.id="socialUse";use.type="checkbox";use.autocomplete="off";label.prepend(use);
    const detail=put(box,"div",""), result=put(box,"div","");
    result.setAttribute("aria-live","polite");
    const rows=[];
    function build() {
      put(detail,"p","Compare employer IDs on the originals and group statements from the same employer. Use the final corrected amounts only. Enter 0 for a blank box. Exclude Medicare tax. Stop for railroad compensation, uncollected tax, employer corrections, a common paymaster or uncertain employer grouping.");
      base.jobs.forEach(([wages],i)=>{
        const group=put(detail,"fieldset","");
        put(group,"legend","W-2 "+(i+1)+" · box 1 "+money(wages));
        const employer=put(put(group,"label","Employer"),"select","");
        employer.id="socialEmployer"+i;employer.autocomplete="off";
        if(i) put(employer,"option","Choose employer").value="";
        put(employer,"option",i?"Different employer":"First employer").value=String(i);
        for(let j=0;j<i;j++) put(employer,"option","Same as W-2 "+(j+1)).value=String(j);
        const amount=(key,label)=>{
          const input=put(put(group,"label",label),"input","");
          input.autocomplete="off";input.inputMode="decimal";input.id="social"+key+i;input.maxLength=10;
          return input;
        };
        const wage=amount("Wages","Box 3 · Social Security wages");
        const withheld=amount("Tax","Box 4 · Social Security tax");
        const tips=amount("Tips","Box 7 · Social Security tips");
        rows.push(()=>({employer:employer.value===""?null:Number(employer.value),
          wages:wage.value,withheld:withheld.value,tips:tips.value}));
      });
    }
    function sync() {
      recipients.use("social",use.checked);
      detail.hidden=!use.checked;
      if(use.checked) {
        if(!rows.length) build();
      } else {
        for(const field of detail.querySelectorAll("input,select")) field.value="";
        rows.length=0;
        detail.replaceChildren();
        result.replaceChildren();
      }
    }
    function read(data,show=false) {
      if(!use.checked) return data;
      const claim=calculate(data,recipients.read(),rows.map(get=>get()));
      const next=apply(data,claim);
      if(show) {
        for(const row of claim.summaries) if(row.employers)
          put(result,"p",(row.owner==="primary"?"You":"Spouse")+" · Boxes 3 and 7 "+money(row.wages/100)+
            " · Box 4 "+money(row.withheld/100)+" · Excess "+money(row.excess/100));
        put(result,"strong",claim.credit?"Schedule 3 line 11 · "+money(claim.credit)+
          " · With extension payments, Form 1040 line 31 · "+money(next.lines["1040"]["31"]):
          "No whole-dollar Social Security credit. Check the entries against payroll records.");
      }
      return next;
    }
    box.addEventListener("input",()=>{sync();changed();});
    return {read,display(data) {
      result.replaceChildren();
      if(!data) return null;
      try {return read(data,true);}
      catch(error) {put(result,"p",error.message);return null;}
    },reset(){use.checked=false;sync();}};
  }
  return {calculate,apply,mount};
})();
