// Private filing details never enter the interview packet. California asks
// about residence at filing, separately from the mailing address and the
// qualifying rental period during the tax year.
const TaxResidence=(()=>{
  const last=adult=>[adult.last,adult.suffix].filter(Boolean).join(" ");
  const isMailbox=s=>/^\s*(?:P\.?\s*O\.?|POST OFFICE)\s*(?:BOX|BX)\b/i.test(s);
  function entries(data,person,add) {
    const policy=data.assembly.residence, details=person.filing;
    if(!details || !["same","different","none"].includes(details.residence))
      throw Error("Choose the principal residence treatment for Form 540.");
    if(!!person.spouse!==data.joint) throw Error("Check the spouse against the filing status.");
    for(const [adult,prefix] of [[person.primary,""],[person.spouse,"spouse"]]) {
      if(!adult) continue;
      const key=k=>prefix?prefix+k[0].toUpperCase()+k.slice(1):k;
      if(adult.suffix) {
        if(!policy.suffixes.includes(adult.suffix)) throw Error("Check the generational suffix.");
        add("CA540",key("suffix"),adult.suffix);
      }
      if(adult.priorLast) {
        if(adult.priorLast.trim().toUpperCase()===adult.last.trim().toUpperCase())
          throw Error("Use the prior name field only for a different last name.");
        add("CA540",key("priorLast"),adult.priorLast);
      }
      if(adult.fund===true) add("1040",key("fund"),true);
    }
    const {residence,county,physical,contact,phone,email}=details;
    if(residence!=="none") {
      if(!county?.trim()) throw Error("Enter the county of your home at filing.");
      add("CA540","county",county);
      if(residence==="same") {
        if(isMailbox(person.address.street)) throw Error("Use a physical address for your home.");
        add("CA540","same",true);
      } else {
        if(!physical?.street?.trim() || !physical.city?.trim() || !/^9[0-6]\d{3}$/.test(physical.zip) ||
           isMailbox(physical.street)) throw Error("Enter a physical California street, city and ZIP.");
        const keys=["street","unit","city","zip"];
        if(keys.every(k=>(physical[k]||"").trim().toUpperCase()===(person.address[k]||"").trim().toUpperCase()))
          throw Error("The two addresses match. Check the residence choice.");
        for(const k of keys) add("CA540","physical"+k[0].toUpperCase()+k.slice(1),physical[k]||"");
        add("CA540","physicalState",policy.state);
      }
    }
    if(!contact) return;
    if(!["federal","state","both"].includes(contact) || (!phone && !email) ||
       (phone && !/^[2-9]\d{2}[2-9]\d{6}$/.test(phone)) ||
       (email && (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) || email.length>60)))
      throw Error("Check your contact choice, 10-digit US phone or single email address.");
    for(const doc of contact==="both"?["1040","CA540"]:[contact==="state"?"CA540":"1040"]) {
      if(phone) add(doc,"phone",phone);
      if(email) add(doc,"email",email);
    }
  }

  function mount(box,base,put) {
    const rules=base.assembly.residence;
    function section(title) {
      const group=put(box,"fieldset","");
      put(group,"legend",title);
      return group;
    }
    function input(group,id,label,limit=32) {
      const field=put(put(group,"label",label),"input","");
      field.autocomplete="off";field.id=id;field.maxLength=limit;
      return field;
    }
    function select(group,id,label,options) {
      const field=put(put(group,"label",label),"select","");
      field.autocomplete="off";field.id=id;
      for(const [value,text] of options) put(field,"option",text).value=value;
      return field;
    }
    const heading=section("California home at filing");
    const residence=select(heading,"residenceMode","Did you file a "+rules.priorYear+" California resident return?",[
      ["","Choose…"],["none","No · leave residence blank"],["same","Yes · home matches mailing address"],
      ["different","Yes · different home address"]]);
    const county=input(heading,"filingCounty","County of your home today");
    const physical=section("Current physical address in California");
    const street=input(physical,"physicalStreet","Street address"), unit=input(physical,"physicalUnit","Unit if any",8);
    const city=input(physical,"physicalCity","City"), zip=input(physical,"physicalZip","California ZIP",5);
    zip.inputMode="numeric";
    const personal=section("Names and federal election · optional");
    function person(key,who) {
      const suffix=select(personal,key+"Suffix",who+" · suffix",[["","None"],...rules.suffixes.map(s=>[s,s])]);
      const prior=input(personal,key+"Prior",who+" · "+rules.priorYear+" last name only if different",24);
      const fund=input(personal,key+"Fund",who+" · direct $"+rules.electionDollars+" to the Presidential Election Campaign Fund");
      fund.type="checkbox";
      return ()=>({suffix:suffix.value,priorLast:prior.value.trim(),fund:fund.checked});
    }
    const primary=person("primary","You"), spouse=base.joint?person("spouse","Spouse"):null;
    put(box,"p","Use generational suffixes only. Verify each adult’s choice with them. The fund checkboxes do not change tax or refund.");
    const group=section("Optional contact information");
    const contact=select(group,"contactScope","Include contact details on",[
      ["","Neither return"],["state","California only"],["federal","Federal only"],["both","Both returns"]]);
    const phone=input(group,"contactPhone","Daytime phone · 10 digits",10), email=input(group,"contactEmail","Email address",60);
    phone.type="tel";phone.inputMode="numeric";email.type="email";
    put(box,"p","When a federal copy is required with California, it includes federal contact information. Your selected details also appear in unencrypted downloads.");
    function sync() {
      county.parentElement.hidden=!["same","different"].includes(residence.value);
      if(county.parentElement.hidden) county.value="";
      physical.hidden=residence.value!=="different";
      if(physical.hidden) for(const field of [street,unit,city,zip]) field.value="";
      for(const field of [phone,email]) {
        field.parentElement.hidden=!contact.value;
        if(!contact.value) field.value="";
      }
    }
    residence.onchange=sync;
    contact.onchange=sync;
    function clear() {
      for(const field of box.querySelectorAll("input,select")) {
        if(field.type==="checkbox") field.checked=false;
        else field.value="";
      }
      sync();
    }
    clear();
    return {clear,read(person){
      if(!residence.value) {
        residence.focus();
        throw Error("Answer the prior-year California residence question in step 3.");
      }
      const address=residence.value==="different"?{street:street.value.trim(),unit:unit.value.trim(),
        city:city.value.trim(),zip:zip.value.trim()}:null;
      return {...person,primary:{...person.primary,...primary()},
        spouse:spouse?{...person.spouse,...spouse()}:null,
        filing:{residence:residence.value,county:county.value.trim(),physical:address,
          contact:contact.value,phone:phone.value.trim(),email:email.value.trim()}};
    }};
  }
  return {entries,last,mount};
})();
