// Private interview for work-related care provided in California. The
// calculation never needs a name, SSN, provider EIN or street address.
const DependentCare=(()=>{
  function amount(value,field) {
    if(typeof value!=="string" || !/^(0|[1-9]\d{0,6})$/.test(value))
      throw Error("Enter whole dollars for "+field+".");
    return Number(value);
  }
  const total=values=>values.reduce((sum,n)=>sum+n,0);
  const rate=(table,agi)=>table.find(([top])=>top===null||agi<=top)?.[1]||0;
  function earnings(base,owners) {
    if(!Array.isArray(owners) || owners.length!==base.jobs.length) throw Error("Review each W-2 owner.");
    const cents={primary:0,spouse:0};
    base.jobs.forEach(([wage],i)=>{
      const key=owners[i];
      if(key!=="primary" && !(base.joint && key==="spouse")) throw Error("Choose the recipient of W-2 "+(i+1)+".");
      cents[key]+=Math.round(wage*100);
    });
    function earned(key) {
      const se=base.lines["SE-"+key];
      return Math.round(cents[key]/100)+(se?se["3"]-se["13"]:0);
    }
    const primary=earned("primary"), spouse=base.joint?earned("spouse"):primary;
    if(!Number.isSafeInteger(primary) || !Number.isSafeInteger(spouse) || Math.min(primary,spouse)<=0)
      throw Error("Verify earned income for each filer. Student, disability and other special rules need separate review.");
    return [primary,spouse];
  }
  function calculate(base,amt,input) {
    const rules=base.assembly.dependentCare;
    if(!base.kids || base.business || base.care || rules?.method!=="work-related-care-v1" ||
       !Array.isArray(input.children) || input.children.length!==base.kids ||
       !Array.isArray(input.providers) || !input.providers.length || input.providers.length>rules.providerLimit)
      throw Error("Check the eligible children, care providers and annual rules.");
    const [first,second]=earnings(base,input.owners);
    const children=[], us={}, state={};
    let cost=0,allocated=0;
    input.children.forEach((row,index)=>{
      if(row===null) return;
      const paid=amount(row.paid,"each qualifying child, including zero");
      const covered=amount(row.covered,"benefits used for each child");
      if(covered>paid) throw Error("Benefits exceed the expenses for child "+(index+1)+".");
      cost+=paid;
      allocated+=covered;
      children.push({index,net:paid-covered});
    });
    if(!cost) throw Error("Select qualifying children and enter the expenses actually paid.");
    const payments=input.providers.map((value,i)=>amount(value,"provider "+(i+1)));
    if(payments.includes(0)||total(payments)!==cost)
      throw Error("Provider payments must equal the total expenses for all qualifying children.");
    payments.forEach((paid,i)=>us["paid"+i]=state["paid"+i]=paid);
    const benefit=amount(input.benefit,"total unreduced W-2 box 10 benefits excluded from wages");
    const cap=children.length===1?rules.one:rules.multiple;
    if(benefit) {
      const plan=amount(input.plan,"your annual dependent care plan maximum");
      const limit=Math.min(rules.benefitLimit,plan);
      if(benefit>Math.min(cost,first,second,limit))
        throw Error("Possible taxable benefits. Stop and recalculate wages, income and credits separately.");
      Object.assign(us,{"12":benefit,"13":0,"14":0,"15":benefit,"16":cost,"17":benefit,
        "18":first,"19":second,"20":benefit,"21":limit,"22":0,"23":benefit,"24":0,
        "25":benefit,"26":0,"27":cap,"28":benefit,"29":Math.max(0,cap-benefit)});
    }
    if(allocated!==benefit) throw Error("Match each child’s covered expenses to the combined W-2 benefits.");
    const net=cost-benefit, eligible=Math.max(0,Math.min(cap-benefit,net));
    const agi=base.lines["1040"]["11a"], percent=rate(rules.creditPercent,agi);
    const multiplier=rate(rules.californiaPercent,agi);
    const limit=base.lines["1040"]["16"]+amt.us["11"];
    const allowed=Math.min(first,second,eligible), potential=Math.round(allowed*percent/100);
    if(!percent) throw Error("Check the annual care credit percentage.");
    if(!benefit && (!potential || !limit)) throw Error("No federal tax to offset. Recheck eligibility separately.");
    if(eligible>0 && limit>0) {
      if(benefit) Object.assign(us,{"30":net,"31":eligible});
      children.forEach(({net},i)=>us["expenses"+i]=state["expenses"+i]=net);
      Object.assign(us,{"3":eligible,"4":first,"5":second,"6":allowed,"7":agi,"8":percent,
        "9a":potential,"9b":0,"9c":potential,"10":limit,"11":Math.min(limit,potential)});
    }
    const stateAmount=Math.round(potential*multiplier/100);
    const room=Math.max(0,base.lines.CA540["35"]-amt.ca["24"]);
    const claim=stateAmount>0 && room>0 && limit>0;
    const sources=[];
    if(claim) {
      if(benefit) {
        for(let i=12;i<=31;i++) state[i+1]=us[i];
        state["33"]=eligible;
      }
      Object.assign(state,{"3":eligible,"4":first,"5":second,"6":allowed,"7":percent,"8":potential,
        "9":multiplier,"10":stateAmount,"11":0,"12":stateAmount});
      if(!Array.isArray(input.funds) || input.funds.length>rules.fundRows)
        throw Error("Review the other funds used to support the household.");
      for(const {source,paid} of input.funds) {
        if(!/^[A-Za-z][A-Za-z .&-]{0,33}$/.test(source)) throw Error("Use a brief source such as Interest. Leave out names and IDs.");
        const value=amount(paid,"each additional household source");
        if(!value) throw Error("Remove unused sources or enter the full amount received.");
        state["funds"+sources.length]=value;
        sources.push(source);
      }
    }
    return {us,state:claim?state:null,first,second,children,payments,sources,eligible,benefit,stateAmount,room,multiplier};
  }

  function entries(data,person,add) {
    const care=data.care;
    if(!care) return;
    if(care.benefit) add("2441","22no",true);
    care.payments.forEach((_,i)=>{
      add("2441","notEmployee"+i,true);
      if(care.state) add("CA3506","organization"+i,true);
    });
    care.sources.forEach((s,i)=>add("CA3506","source"+i,s));
    if(!person) return;
    const adult=person.primary;
    const name=who=>[who.first,who.middle,TaxResidence.last(who)].filter(Boolean).join(" ");
    const names=[adult,person.spouse].filter(Boolean).map(name).join(" & ");
    const dashed=s=>s.slice(0,3)+"-"+s.slice(3,5)+"-"+s.slice(5);
    const forms=care.state?["2441","CA3506"]:["2441"];
    for(const doc of forms) {
      add(doc,"names",names);
      add(doc,"ssn",doc==="2441"?dashed(adult.ssn):adult.ssn);
    }
    const used=new Set();
    if(person.providers?.length!==care.payments.length) throw Error("Review the care provider details.");
    person.providers.forEach(({name,ein,street,city,zip,phone},i)=>{
      if(!/^[0-9]{9}$/.test(ein) || ein.startsWith("00") || used.has(ein) || !name || !street || !city ||
         !/^9[0-6]\d{3}$/.test(zip) || /\bP\.?\s*O\.?\s*BOX\b/i.test(street) ||
         (care.state && !/^[2-9]\d\d[2-9]\d{6}$/.test(phone)))
        throw Error("Check provider "+(i+1)+" and its unique EIN, telephone and California street address.");
      used.add(ein);
      const address=street+", "+city+", CA "+zip;
      for(const doc of forms) {
        add(doc,"provider"+i,name);
        add(doc,"address"+i,doc==="2441"?street+"\n"+city+", CA "+zip:address);
        add(doc,"providerEin"+i,doc==="2441"?ein.slice(0,2)+"-"+ein.slice(2):ein);
      }
      if(care.state) {
        add("CA3506","phone"+i,phone);
        add("CA3506","site"+i,address);
      }
    });
    care.children.forEach(({index},i)=>{
      const child=person.children[index];
      const oldest=data.assembly.year-data.assembly.dependentCare.ageLimit+"-01-01";
      if(!child || child.dob<=oldest) throw Error("Verify age on the dates of care for child "+(index+1)+".");
      if(care.us["3"]===undefined) return;
      for(const doc of forms) {
        add(doc,"first"+i,child.first);
        add(doc,"last"+i,child.last);
        add(doc,"ssn"+i,doc==="2441"?dashed(child.ssn):child.ssn);
      }
      if(care.state) add("CA3506","dob"+i,child.dob.slice(5,7)+"/"+child.dob.slice(8)+"/"+child.dob.slice(0,4));
    });
  }
  function mount(box,base,put,money,group,changed) {
    const policy=base.assembly.dependentCare;
    const check=(parent,text,id)=>{
      const label=put(parent,"label",text), input=put(label,"input","");
      input.type="checkbox";input.autocomplete="off";input.id=id;
      label.prepend(input);
      return input;
    };
    function field(parent,label,id,text=false) {
      const input=put(put(parent,"label",label),"input","");
      input.autocomplete="off";input.id=id;input.maxLength=text?34:7;
      if(!text) input.inputMode="numeric";
      return input;
    }
    put(box,"h3","Child care while working");
    const use=check(box,"I paid for qualifying care or have dependent care benefits in W-2 box 10.","careUse");
    const detail=put(box,"div",""), result=put(box,"div","");
    const providers=document.createElement("div");
    providers.id="careIdentity";
    result.setAttribute("aria-live","polite");
    const owners=[], children=[], payments=[], funds=[];
    let benefit,plan,providerFields=[],providerKey="";
    function build() {
      put(detail,"p","Use whole dollars for care incurred and paid in "+base.assembly.year+
        " at up to "+policy.providerLimit+" California centers. Each filer must have worked or looked for work during care. Include eligible preschool and day camp. Exclude tuition from kindergarten onward, overnight camp and subsidies.");
      const jobs=put(detail,"fieldset","");
      put(jobs,"legend","Earnings and dependent care benefits");
      if(base.joint) base.jobs.forEach(([w],i)=>{
        const owner=put(put(jobs,"label","W-2 "+(i+1)+" · "+money(w)),"select","");
        owner.id="careOwner"+i;owner.autocomplete="off";
        for(const [v,t] of [["","Choose recipient"],["primary","You"],["spouse","Spouse"]]) put(owner,"option",t).value=v;
        owners.push(owner);
      });
      benefit=field(jobs,"Combined box 10 excluded from wages · enter 0 if none","careBenefits");
      plan=field(jobs,"Annual plan maximum","carePlan");
      put(detail,"p","Select every qualifying child under "+policy.ageLimit+" when care was provided, even if you paid for only one. Include only care before the birthday that ends eligibility. Use the same child order in step 3.");
      for(let i=0;i<base.kids;i++) {
        const active=check(detail,"Child "+(i+1)+" qualifies","careChild"+i);
        const row=put(detail,"fieldset","");
        const paid=field(row,"Expenses before benefits · include zero","carePaid"+i);
        const covered=field(row,"Part covered by benefits · include zero","careCovered"+i);
        children.push({active,row,paid,covered});
      }
      const costs=put(detail,"fieldset","");
      put(costs,"legend","Payments to centers including amounts paid by your employer");
      for(let i=0;i<policy.providerLimit;i++)
        payments.push(field(costs,"Provider "+(i+1)+(i?" · optional":""),"careProvider"+i));
      if(rate(policy.californiaPercent,base.lines["1040"]["11a"])) {
        const sources=put(detail,"details","");
        put(sources,"summary","California · Other funds supporting this household");
        put(sources,"p","For a state credit, list all amounts received and used for household support outside earned income. Include interest, rental income, child support or other funds as applicable. Use general labels without personal details.");
        for(let i=0;i<policy.fundRows;i++) {
          const row=put(sources,"fieldset","");
          funds.push({source:field(row,"Source "+(i+1),"careSource"+i,true),paid:field(row,"Amount","careFunds"+i)});
        }
      }
    }
    function erase() {
      for(const field of detail.querySelectorAll("input,select")) field.value="";
      detail.replaceChildren();
      owners.length=children.length=payments.length=funds.length=0;
      benefit=plan=null;
    }
    function sync() {
      detail.hidden=!use.checked;
      if(!use.checked) {erase();return;}
      if(!benefit) build();
      const benefits=Number(benefit.value)>0;
      plan.parentElement.hidden=!benefits;
      if(!benefits) plan.value="";
      for(const child of children) {
        child.row.hidden=!child.active.checked;
        child.covered.parentElement.hidden=!benefits;
        if(!child.active.checked) child.paid.value="";
        if(!benefits||!child.active.checked) child.covered.value="";
      }
    }
    function providerInputs(care) {
      const key=care?care.payments.length+"-"+!!care.state:"";
      if(providerKey===key) return;
      providerKey=key;
      if(care) document.getElementById("identity").append(providers);
      for(const field of providers.querySelectorAll("input")) field.value="";
      providers.replaceChildren();
      providerFields=care?care.payments.map((_,i)=>group("Care center "+(i+1),{
        name:"Organization name",ein:"EIN · 9 digits",street:"Street where care was provided",city:"California city",
        zip:"California ZIP",...(care.state?{phone:"Phone · 10 digits"}:{})},providers)):[];
    }
    function read(amt) {
      if(!use.checked) return amt.data;
      if(Number(benefit.value)>0 && children.some(c=>c.active.checked && !c.covered.value))
        throw Error("Enter the covered amount for each qualifying child, including zero.");
      const care=calculate(base,amt,{
        owners:base.joint?owners.map(o=>o.value):base.jobs.map(()=>"primary"),
        children:children.map(c=>c.active.checked?{paid:c.paid.value,covered:c.covered.value||"0"}:null),
        providers:payments.map(p=>p.value).filter((v,i)=>i===0||v),
        benefit:benefit.value,plan:plan.value,
        funds:funds.map(r=>({source:r.source.value.trim(),paid:r.paid.value})).filter(f=>f.source||f.paid)
      });
      return HouseholdTax.project(base,amt.us,amt.ca,care);
    }
    function display(amt) {
      result.replaceChildren();
      if(!amt) {providerInputs(null);return null;}
      try {
        const data=read(amt), care=data.care, f=data.lines["1040"], ca=data.lines.CA540;
        providerInputs(care);
        if(care) {
          put(result,"p","Earned income · You "+money(care.first)+(base.joint?" · Spouse "+money(care.second):"")+
            " · Excluded benefits "+money(care.benefit)+" · Expenses after cap and benefits "+money(care.eligible));
          put(result,"strong","Care credit · Federal "+money(f["20"]||0)+" · California "+money(ca["40"]||0));
          if(!care.multiplier) put(result,"p","Federal AGI exceeds the California limit.");
          else if(care.stateAmount>care.room) put(result,"p","California tentative credit "+money(care.stateAmount)+" · Available tax after minimum tax "+money(care.room)+".");
          if(care.state) put(result,"p","Verify all other household funds above for FTB 3506 Part I.");
        }
        if(care||amt.us["11"]) put(result,"p","Updated child tax credit "+money(f["19"])+" · Refundable portion "+money(f["28"]));
        return data;
      } catch(error) {
        providerInputs(null);
        put(result,"p",error.message);
        return null;
      }
    }
    box.addEventListener("input",()=>{sync();changed();});
    return {display,read,providers:()=>providerFields.map(get=>get()),reset(){
      use.checked=false;sync();providerInputs(null);result.replaceChildren();
    }};
  }
  return {calculate,entries,mount};
})();
