// California LLC supplemental statement. Keep shares in cents so the
// household's strict Schedule P threshold is tested before rounding.
const MemberReceipts = (() => {
  function amounts(data) {
    const ca=data.lines.CA568, us=data.lines["1065"], rules=data.assembly.memberReceipts;
    const gross=ca.B1c;
    if(rules.method!=="year-end-interest-v1" || ![ca.B1a,ca.B1b,gross].every(v=>Number.isSafeInteger(v) && v>=0 && v<=99999999) ||
        ca.B1a-ca.B1b!==gross || us["1a"]!==ca.B1a || us["1b"]!==ca.B1b || us["1c"]!==gross)
      throw Error("Check California and federal gross receipts, returns and allowances.");
    const interests=directInterests(data);
    // Schedule P uses the year-end profit or loss interest for an ongoing
    // entity. Neither family attribution nor box 14c changes that share.
    const result=ca.B23;
    if(!Number.isSafeInteger(result) || us["23"]+(ca.K1c||0)!==result) throw Error("Check the LLC profit or loss.");
    const basis=result>0?"profit":result<0?"loss":null;
    const exact=interests.map(row=>row && basis ? gross*row[result>0?0:1]/100 : null);
    return {total:gross*100,exact,basis,automatic:exact.every(Number.isSafeInteger)};
  }
  function shares(data,choice) {
    const {exact,automatic}=amounts(data);
    if(choice?.verified!==true || !["direct","entered"].includes(choice.mode))
      throw Error("Confirm the California member receipts and zone income first.");
    if(choice.mode==="direct" && automatic) return exact;
    if(choice.mode!=="entered" || !Array.isArray(choice.values) || choice.values.length!==exact.length)
      throw Error("Enter each member’s verified share of gross receipts.");
    const values=exact.map((_,i)=>MinimumTax.cents(choice.values[i],"member "+(i+1)+" receipts"));
    return reconcile(data,values);
  }
  function reconcile(data,values) {
    const {total,exact}=amounts(data);
    if(!Array.isArray(values) || values.length!==exact.length) throw Error("Check each member’s receipts.");
    exact.forEach((expected,i)=>{
      const value=values[i];
      if(!Number.isSafeInteger(value) || value<0) throw Error("Check member receipt amounts.");
      if(expected!==null && (value<Math.floor(expected) || value>Math.ceil(expected)))
        throw Error("Check the direct interest for member "+(i+1)+". Complete other allocations separately.");
    });
    if(values.reduce((sum,n)=>sum+n,0)!==total)
      throw Error("Member receipts must add up to Form 568 Schedule B line 1c.");
    return values;
  }
  function project(base,choice) {
    if(!choice || choice.mode==="separate") return base;
    return {...base,memberReceipts:shares(base,choice)};
  }
  function page(data,person,i) {
    const rules=data.assembly.memberReceipts, member=person?.members[i], company=person?.company;
    const annual=data.lines[memberCopy("CAK1",i)][data.assembly.annualTax.memberExpense];
    const receipts=data.memberReceipts;
    if((!receipts && annual===undefined) || (receipts && !Number.isSafeInteger(receipts[i])) ||
        (person && (!company || !member)))
      throw Error("Check the California member and receipt amount.");
    return {
      id:memberCopy("CAReceipts",i),year:data.assembly.year,memberIndex:i,memberId:member?.ssn,
      identified:!!member,title:"Schedule K-1 (568) · "+(annual===undefined?"Line "+rules.line:
        receipts?"Lines 1, 18c and "+rules.line:"Lines 1 and 18c"),
      subtitle:annual===undefined?"Supplemental information · Columns (b) and (d)":"Supplemental information for a California resident member",
      details:[
        company?"LLC · "+company.name+" · EIN "+displayEin(company.ein):
          "LLC ________________________________________   EIN __________________",
        member?"Member · "+member.name+" · ID "+member.ssn:
          "Member "+(i+1)+" ____________________________________   ID __________________",
        ...(annual===undefined?[]:[
          "Annual LLC tax deducted federally and disallowed by California.",
          "Line 1 column (c) includes this addition. Line 18c reports the same expense.",
          "Do not add the amount to income twice or treat it as a personal tax payment."
        ]),
        ...(receipts?["Member's proportionate interest after returns and allowances.",
        "For Schedule P (540), combine your shares from all owned trades or businesses.",
        "Review the taxable income exclusion separately. These receipts are not net income."]:[])
      ],
      cents:true,rows:[
        ...(annual===undefined?[]:[["Annual LLC tax · nondeductible expense",annual*100]]),
        ...(receipts?[["Gross receipts less returns and allowances",receipts[i]],
        ["Business income apportioned to "+rules.zones.join(", "),0],
        ["Business capital gain or loss included above",0]]:[])
      ]
    };
  }
  // Validate both the full print set and the single-recipient download.
  function verify(data,docs,pages) {
    if(!data.business) return;
    const rules=data.assembly.memberReceipts, values=data.memberReceipts;
    const pending=pages.filter(p=>p.id.startsWith("CAReceipts-"));
    if(values) reconcile(data,values);
    for(const i of data.members.keys()) {
      const entries=docs[memberCopy("CAK1",i)];
      if(!entries) continue;
      const fields=key=>entries.filter(e=>e.key===key);
      if(!rules.columns.every(key=>fields(key).length===(values?1:0) && (!values || fields(key)[0].value===rules.marker)))
        throw Error("Check both columns of California Schedule K-1 line "+rules.line+".");
      const policy=data.assembly.annualTax, row=data.lines[memberCopy("CAK1",i)];
      const share=row[policy.memberAdjustment];
      if(share!==undefined) {
        for(const key of [policy.memberAdjustment,"1d","18cc",policy.memberExpense])
          if(fields(key).length!==1 || fields(key)[0].value!==String(row[key]))
            throw Error("Check the California annual tax share for member "+(i+1)+".");
        if(share!==row[policy.memberExpense] || row["1d"]!==row["1b"]+share)
          throw Error("The member’s income and nondeductible expense disagree.");
      }
      if(!values && share===undefined) continue;
      const index=pending.findIndex(p=>p.id===memberCopy("CAReceipts",i));
      const item=pending[index], id=fields("ssn")[0]?.value;
      const person=id?{company:{name:fields("name")[0]?.value,ein:fields("ein")[0]?.value},
        members:{[i]:{name:fields("member")[0]?.value,ssn:id}}}:null;
      if(!item || JSON.stringify(item)!==JSON.stringify(page(data,person,i)))
        throw Error("Check the California receipt statement for member "+(i+1)+".");
      pending.splice(index,1);
    }
    if(pending.length) throw Error("Unexpected California receipt statement.");
  }
  function mount(box,base,put,money) {
    const {total,exact,basis,automatic}=amounts(base), rules=base.assembly.memberReceipts;
    put(box,"h3","California member receipts · Schedule K-1 (568) line "+rules.line);
    put(box,"p","Schedule B line 1c is "+money(total/100)+". Give each member only their share for California minimum tax. Check direct ownership against the agreement and books.");
    if(basis) put(box,"p","Use each member’s year-end "+basis+" interest. Do not apply Schedule B family attribution.");
    const mode=put(put(box,"label","Supplemental statement"),"select","");
    mode.id="receiptMode";
    put(mode,"option","Complete separately").value="separate";
    if(automatic) put(mode,"option","Review direct ownership shares").value="direct";
    else put(box,"p","The packet needs an allocation review or cent rounding. Enter verified shares to the cent.");
    put(mode,"option","Enter verified shares").value="entered";
    const group=put(box,"fieldset","");
    put(group,"legend","Member shares after returns and allowances");
    const fields=base.members.map((alias,i)=>{
      const input=put(put(group,"label","Member "+(i+1)+" · "+alias),"input","");
      input.id="receiptShare"+i;
      input.autocomplete="off";
      input.inputMode="decimal";
      input.maxLength=11;
      return input;
    });
    const status=put(group,"p","");
    const label=put(group,"label","I checked each direct share. Line 1c covers all receipts after returns and allowances. No sale, liquidation, other receipts, special allocations, "+rules.zones.join(", ")+" income or related gains or losses apply. I will attach each statement to its matching K-1 and review any other disclosures separately.");
    const verified=put(label,"input","");
    verified.type="checkbox";
    verified.id="receiptVerified";
    label.prepend(verified);
    const choice=()=>({mode:mode.value,verified:verified.checked,values:fields.map(f=>f.value)});
    function check() {
      verified.checked=false;
      verified.disabled=true;
      status.textContent="";
      if(group.hidden) return;
      try {
        shares(base,{...choice(),verified:true});
        status.textContent="All shares reconcile to "+money(total/100)+".";
        verified.disabled=false;
      } catch(error) {status.textContent=error.message;}
    }
    function update() {
      group.hidden=mode.value==="separate";
      fields.forEach((input,i)=>{
        input.readOnly=mode.value==="direct";
        input.value=input.readOnly?(exact[i]/100).toFixed(2):"";
      });
      check();
    }
    mode.oninput=update;
    fields.forEach(f=>f.oninput=check);
    return {read:()=>project(base,choice()),reset(){mode.value="separate";update();}};
  }
  return {mount,project,page,verify,amounts};
})();
