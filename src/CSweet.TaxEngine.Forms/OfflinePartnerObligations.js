// Item K3 is a question about recognized payment obligations, not a
// second liability allocation. Item D in California asks about the member.
const PartnerObligations=(()=>{
  function policy(data) {
    const rule=data.assembly.obligations;
    if(rule?.method!=="recognized-payments-v1" || data.assembly.year!==data.partnershipReview.year)
      throw Error("Check the partner obligations edition.");
    return rule;
  }
  function check(data,rows) {
    const rule=policy(data);
    if(!Array.isArray(rows) || rows.length!==data.members.length) throw Error("Review every member’s obligations.");
    for(const [i,row] of rows.entries()) {
      const id=memberCopy("K1",i);
      if(!row || row.id!==id || typeof row.state!=="boolean" || !Array.isArray(row.items) ||
          !Number.isSafeInteger(data.lines[id].D5))
        throw Error("Check the member, liability shares and California item D for "+id+".");
      checkItems(rule,row.items,id);
    }
  }
  function checkItems(rule,items,id) {
    if(items.length>rule.maxItems) throw Error("Check the obligation count.");
    const seen=new Set();
    for(const item of items) {
      const {party,type,ref,amount}=item;
      if(!["member","related"].includes(party) || !Object.hasOwn(rule.types,type) ||
          typeof ref!=="string" || !/^[A-Za-z0-9][A-Za-z0-9 ./-]{0,21}$/.test(ref) || ref.trim()!==ref ||
          /\d{6}/.test(ref) || seen.has(ref.toUpperCase()) ||
          !Number.isSafeInteger(amount) || amount<0 || amount>99999999999)
        throw Error("Check each obligation, distinct short reference and whole-dollar ending balance for "+id+".");
      seen.add(ref.toUpperCase());
    }
  }
  function project(data,answers) {
    if(!answers) return data;
    if(answers.verified!==true) throw Error("Confirm the federal payment obligations and California answers.");
    check(data,answers.rows);
    return {...data,obligations:structuredClone(answers.rows)};
  }
  function page(data,person,i) {
    return statement(data.assembly.year,policy(data),person,i,data.obligations?.[i]?.items);
  }
  function statement(year,rule,person,i,items) {
    if(!items?.length) return null;
    const company=person?.company, member=person?.members[i];
    const rows=items.map(({type,ref,party,amount})=>[
      (party==="member"?"Member":"Related person")+" · "+rule.types[type]+" · "+ref,amount]);
    rows.push(["Aggregate ending balance",items.reduce((n,r)=>n+r.amount,0)]);
    return {id:memberCopy(rule.member,i),year,identified:!!company,
      memberIndex:i,memberId:member?.ssn,title:"Payment obligations · Item K3",
      subtitle:year+" Schedule K-1 (Form 1065) · Box 20 · Code X",
      details:[company?"Partnership · "+company.name+" · EIN "+displayEin(company.ein):
          "Partnership _____________________________________   EIN __________________",
        member?"Partner · "+member.name+" · ID "+member.ssn:
          "Partner "+(i+1)+" _____________________________________   ID __________________",
        "Recognized payment obligations at year end. Check each agreement separately.",
        "These balances do not increase your reported share of liabilities in item K1."],rows};
  }
  function verify(data,docs,pages) {
    const rule=policy(data), pending=pages.filter(p=>p.id.startsWith(rule.member+"-"));
    if(data.obligations) check(data,data.obligations);
    for(const i of data.members.keys()) {
      const us=docs[memberCopy("K1",i)], ca=docs[memberCopy("CAK1",i)], row=data.obligations?.[i];
      if(!us && !ca) continue;
      const active=!!row?.items.length;
      for(const [form,entries,key,needed] of [["K1",us,"obligation",active],["CAK1",ca,"memberObligation",!!row?.state]]) {
        const values=entries?.filter(e=>e.key===key);
        if(!values || values.length!==Number(needed) || needed && values[0].value!==data.maps[form][key][1])
          throw Error("Check both payment obligation answers for member "+(i+1)+".");
      }
      if(!active) continue;
      const value=k=>us.find(e=>e.key===k)?.value;
      const ein=value("ein")?.replace("-",""), ssn=value("ssn");
      const name=value("company")?.split("\n")[0], member=value("member")?.split("\n")[0];
      if([ssn,name,member].some(v=>!!v!==!!ein)) throw Error("Check the code X identity.");
      const person=ein?{company:{name,ein},members:{[i]:{ssn,name:member}}}:null;
      const expected=page(data,person,i), index=pending.findIndex(p=>p.id===expected.id);
      if(index<0 || JSON.stringify(expected)!==JSON.stringify(pending[index]))
        throw Error("Missing or incorrect code X statement for member "+(i+1)+".");
      pending.splice(index,1);
    }
    if(pending.length) throw Error("Unexpected code X statement.");
  }
  function mount(box,data,put,money) {
    const rule=policy(data);
    put(box,"h3","Member guarantees and payment obligations");
    if(!data.members.every((_,i)=>Number.isSafeInteger(data.lines[memberCopy("K1",i)].D5))) {
      put(box,"p","Complete the liability shares first or review federal item K3 and California item D on the originals.");
      return {read:d=>d,reset(){}};
    }
    put(box,"p","Review loan agreements and deficit restoration obligations for each member. Federal item K3 includes recognized obligations of related persons. California item D asks about the member. A debt balance alone cannot answer either question.");
    const enabled=put(put(box,"label","Review the obligations for all members here. Otherwise complete both sets separately."),"input","");
    enabled.type="checkbox";enabled.id="reviewObligations";
    const body=put(box,"div","");
    put(body,"p","Use short references such as Note A and Note B. Omit names, account numbers and tax IDs. Enter each ending balance in whole dollars, including zero when appropriate. Review recognition and attribution separately before confirming.");
    const select=(container,title,choices)=>{
      const input=put(put(container,"label",title),"select","");
      input.autocomplete="off";
      for(const [value,label] of Object.entries({"":"Choose…",...choices})) put(input,"option",label).value=value;
      return input;
    };
    const readers=data.members.map((alias,i)=>{
      const id=memberCopy("K1",i), group=put(body,"fieldset",""), debt=data.lines[id];
      put(group,"legend",id+" · "+alias);
      put(group,"p","Reported recourse share · "+money(debt.D4)+" opening · "+money(debt.D5)+" closing");
      const fed=select(group,"Federal item K3 · Member or related person?",{yes:"Yes",no:"No"});
      const state=select(group,"California item D · Member obligation?",{yes:"Yes",no:"No"});
      const section=put(group,"div",""), list=put(section,"div","");
      const add=put(section,"button","Add obligation"), total=put(section,"p","");
      add.type="button";add.className="clear";
      const records=[];
      function update() {
        const rows=records.map(r=>r.read());
        add.disabled=rows.length>=rule.maxItems;
        total.textContent="Code X · Total ending balance · "+(rows.every(r=>Number.isSafeInteger(r.amount))?
          money(rows.reduce((sum,r)=>sum+r.amount,0)):"Check each amount");
        verified.checked=false;
      }
      function append() {
        const entry=put(list,"fieldset","");
        const party=select(entry,"Obligor",{member:"Member",related:"Related person"});
        const type=select(entry,"Recognized obligation",rule.types);
        const ref=put(put(entry,"label","Short reference"),"input","");
        ref.maxLength=22;ref.autocomplete="off";
        const amount=put(put(entry,"label","Ending balance · USD"),"input","");
        amount.inputMode="numeric";amount.maxLength=11;amount.autocomplete="off";
        const row={read:()=>({party:party.value,type:type.value,ref:ref.value.trim(),
          amount:/^(0|[1-9]\d{0,10})$/.test(amount.value)?Number(amount.value):NaN})};
        records.push(row);
        const remove=put(entry,"button","Remove obligation");
        remove.type="button";remove.className="clear";
        remove.onclick=()=>{records.splice(records.indexOf(row),1);entry.remove();update();box.dispatchEvent(new Event("input",{bubbles:true}));};
        update();
      }
      section.hidden=true;
      fed.onchange=()=>{
        section.hidden=fed.value!=="yes";records.length=0;list.replaceChildren();
        if(!section.hidden) append();
      };
      list.oninput=update;
      add.onclick=()=>{append();box.dispatchEvent(new Event("input",{bubbles:true}));};
      return {read(){
        if(!fed.value || !state.value || (fed.value==="yes")!==!!records.length)
          throw Error("Finish both obligation questions and any code X entries for "+id+".");
        return {id,state:state.value==="yes",items:records.map(r=>r.read())};
      },reset(){fed.value=state.value="";fed.onchange();}};
    });
    const verified=put(put(body,"label","I verified each obligation under the federal rules, the closing balances and the separate California answers against the agreements."),"input","");
    verified.type="checkbox";verified.id="verifyObligations";
    body.oninput=e=>{if(e.target!==verified) verified.checked=false;};
    function change() {
      verified.checked=false;body.hidden=!enabled.checked;
      if(body.hidden) readers.forEach(r=>r.reset());
    }
    enabled.onchange=change;change();
    return {read:d=>enabled.checked?project(d,{verified:verified.checked,rows:readers.map(r=>r.read())}):d,
      reset(){enabled.checked=false;change();}};
  }
  return {project,verify,page,mount,checkItems,statement};
})();
