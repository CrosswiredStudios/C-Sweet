// The full-year resident and no-dependency checks are shared with Form 540.
// Eligibility concerns rent paid on the household's own principal residence.
const RenterCredit=(()=>{
  function terms(data) {
    const rules=data.assembly.residence.renter;
    return data.joint?rules.joint:rules.single;
  }
  function qualify(data,answers) {
    const rule=terms(data);
    if(data.lines.CA540["17"]>rule.maximumAgi) return {reason:"California AGI exceeds the limit."};
    function answer(key) {
      if(!["yes","no"].includes(answers[key])) throw Error("Complete the renter’s credit questions.");
      return answers[key]==="yes";
    }
    if(!answer("paid")) return {reason:"The principal residence rental period is too short."};
    if(answer("exempt")) return {reason:"The property tax exemption excludes this rental."};
    const mine=answer("owner"), theirs=data.joint && answer("spouse");
    if(mine || theirs) {
      if(!data.joint || (mine && theirs) || !answer("apart"))
        return {reason:"The homeowner’s exemption prevents this credit."};
      return {amount:rule.separateHomes};
    }
    return {amount:rule.credit};
  }
  function apply(data,answers) {
    if(!data || !answers) return data;
    const {amount}=qualify(data,answers);
    if(!amount) return data;
    const source=data.lines.CA540, schedule=data.lines.CAP;
    if(data.business || data.renter || source["46"]!==undefined || source["47"]!==(source["40"]||0) ||
       source["48"]!==source["35"]-source["47"] || source["48"]<0 ||
       !Number.isSafeInteger(amount) || amount<=0)
      throw Error("Recheck Form 540 credits before applying the renter’s credit.");
    const ca={...source}, lines={...data.lines,CA540:ca};
    const used=Math.min(amount,ca["48"]);
    // Without Schedule P the qualification record supplies line 46 and
    // line 48 floors at zero. With Schedule P, transfer column (b) instead.
    if(schedule) {
      const remaining=ca["48"];
      if(schedule.III5c!==undefined && schedule.III5c+schedule["24"]!==remaining)
        throw Error("Review Schedule P Part III before claiming rent.");
      lines.CAP={...schedule,III1:ca["35"],III2:schedule["24"],III3:Math.max(0,ca["35"]-schedule["24"]),
        III11:remaining,III15a:amount,III15b:used,III15c:remaining-used};
    }
    ca["46"]=schedule?used:amount;
    ca["47"]+=ca["46"];
    ca["48"]=Math.max(0,ca["35"]-ca["47"]);
    HouseholdTax.settleCalifornia(ca);
    const exemption=answers.owner==="yes"?"primary filer":answers.spouse==="yes" && data.joint?"spouse":null;
    return {...data,lines,renter:{amount,used,exemption}};
  }
  function mount(box,base,put,money,changed) {
    const policy=base.assembly.residence.renter, rule=terms(base), year=base.assembly.year;
    const agi=base.lines.CA540["17"];
    put(box,"h3","California renter’s credit");
    put(box,"p","Form 540 line 17 · "+money(agi)+" · Income limit "+money(rule.maximumAgi));
    if(agi>rule.maximumAgi) {
      put(box,"p","Income is above the limit. No renter’s credit.");
      return null;
    }
    put(box,"p","Review up to "+money(rule.credit)+" for rent paid on your own California home. Exclude properties rented out to others. Keep the rental dates, addresses and landlord contact information with your own records.");
    const toggle=put(put(box,"label","Check whether my household qualifies"),"input","");
    toggle.id="reviewRent";toggle.type="checkbox";toggle.autocomplete="off";toggle.parentElement.prepend(toggle);
    const panel=put(box,"div",""), fields={};
    const question=(id,text)=>{
      const select=put(put(panel,"label",text),"select","");
      select.id="rent-"+id;select.autocomplete="off";
      for(const [key,label] of [["","Choose…"],["yes","Yes"],["no","No"]]) put(select,"option",label).value=key;
      fields[id]=select;
    };
    question("paid","Did you pay rent for at least "+policy.months+" months of "+year+" for your California principal residence, including rented land under a mobile home?");
    question("exempt","For more than half the year, was the rental exempt from property tax without you or the landlord paying possessory interest tax?");
    question("owner","Did you receive a homeowner’s property tax exemption at any time in "+year+"?");
    if(base.joint) {
      question("spouse","Did your spouse receive that exemption?");
      question("apart","Did you and your spouse maintain separate residences for the entire year?");
    }
    const result=put(box,"p","");
    result.setAttribute("aria-live","polite");
    function sync() {
      panel.hidden=!toggle.checked;
      const show=(id,on)=>{
        const field=fields[id];
        field.parentElement.hidden=panel.hidden || !on;
        if(field.parentElement.hidden) field.value="";
      };
      show("paid",true);
      show("exempt",fields.paid.value==="yes");
      show("owner",fields.exempt.value==="no");
      if(base.joint) {
        show("spouse",!!fields.owner.value);
        show("apart",!!fields.spouse.value && fields.spouse.value!==fields.owner.value);
      }
    }
    const answers=()=>toggle.checked?Object.fromEntries(Object.entries(fields).map(([k,v])=>[k,v.value])):null;
    const read=data=>apply(data,answers());
    function display(data) {
      result.textContent="";
      if(!data || !toggle.checked) return data;
      try {
        const next=read(data);
        if(!next.renter) result.textContent=qualify(data,answers()).reason+" No credit applied.";
        else result.textContent="Qualified "+money(next.renter.amount)+" · Tax reduction "+money(next.renter.used)+
          " · Form 540 line 46 "+money(next.lines.CA540["46"])+(next.lines.CAP?" from Schedule P line 15.":".");
        return next;
      } catch(error) {result.textContent=error.message;return null;}
    }
    box.addEventListener("input",()=>{sync();changed();});
    function reset(){toggle.checked=false;sync();result.textContent="";}
    reset();
    return {reset,read,display};
  }
  // Keep qualification evidence separate from every agency form and ZIP.
  function record(box,data,put,money,print) {
    if(!data.renter) return;
    const form=data.lines.CA540, year=data.assembly.year;
    const card=put(box,"details","");
    put(card,"summary","Keep a renter’s credit record");
    put(card,"p","Complete one section for each qualifying home. Leave sections blank to write them by hand. This private record stays separate from both returns. Check your printer or PDF destination before printing.");
    const rows=Array.from({length:2},(_,i)=>{
      const fields=put(card,"fieldset","");
      put(fields,"legend","Rental "+(i+1));
      function input(label,type="text") {
        const field=put(put(fields,"label",label),"input","");
        field.type=type;field.autocomplete="off";field.maxLength=80;
        if(type==="date") {field.min=year+"-01-01";field.max=year+"-12-31";}
        return field;
      }
      return {home:input("Street, city, state and ZIP"),from:input("From","date"),to:input("Through","date"),
        payee:input("Landlord or payee"),address:input("Payee’s mailing address"),phone:input("Payee’s phone","tel")};
    });
    const button=put(card,"button","Print private qualification record");
    const error=put(card,"p","");error.setAttribute("role","alert");
    const erase=()=>{
      for(const row of rows) for(const input of Object.values(row)) input.value="";
      error.textContent="";
    };
    put(card,"button","Clear record details").onclick=erase;
    card.ontoggle=()=>{if(!card.open) erase();};
    button.onclick=()=>{
      error.textContent="";
      const entries=rows.map(row=>Object.fromEntries(Object.entries(row).map(([key,input])=>[key,input.value.trim()])));
      for(const [i,row] of entries.entries()) {
        if(Object.values(row).every(v=>!v)) continue;
        if(!Object.values(row).every(Boolean) || row.from>row.to || !rows[i].from.checkValidity() || !rows[i].to.checkValidity()) {
          error.textContent="Complete rental "+(i+1)+" with dates in "+year+" or leave its entire section blank.";
          return;
        }
      }
      print(page=>{
        const {amount,used,exemption}=data.renter;
        put(page,"h1",year+" · California renter’s credit");
        put(page,"strong","Keep with your records. Do not mail with either return.");
        put(page,"p",(data.joint?"Joint":"Single")+" · California AGI "+money(form["17"])+
          " · Eligible credit "+money(amount)+" · Used "+money(used)+" · Line 46 "+money(form["46"]));
        put(page,"p","Full-year resident, no dependency claim, qualifying principal rent for at least "+
          data.assembly.residence.renter.months+" months. Property tax test met. "+
          (exemption?"Separate homes all year. Homeowner’s exemption claimed by "+exemption+".":"No homeowner’s exemption."));
        const fill=value=>value||"_______________________________________";
        for(const [i,row] of entries.entries()) {
          put(page,"h2","Rental "+(i+1));
          put(page,"p","Home · "+fill(row.home));
          put(page,"p","Dates · "+fill(row.from?row.from+" through "+row.to:""));
          put(page,"p","Payee · "+fill(row.payee));
          put(page,"p","Address · "+fill(row.address));
          put(page,"p","Phone · "+fill(row.phone));
        }
      });
      erase();
    };
    return erase;
  }
  return {apply,qualify,mount,record};
})();
