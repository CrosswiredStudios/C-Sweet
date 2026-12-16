// A local comparison of two outputs from the same edition. Do not open, render,
// decompress or follow any links in the selected files. Accept only the exact
// stored archive layout and incremental saves our own writers can reproduce.
const MemberMatch=(()=>{
  class MemberError extends Error {}
  const limit=2*1024*1024;
  const requireFormat=ok=>{if(!ok) throw new MemberError("Choose the original filled ZIP for one member from this year's LLC guide.");};
  function binary(bytes) {
    let value="";
    for(let i=0;i<bytes.length;i+=8192) value+=String.fromCharCode(...bytes.subarray(i,i+8192));
    return value;
  }
  async function archive(file) {
    requireFormat(file && file.size>0 && file.size<=limit);
    const bytes=new Uint8Array(await file.arrayBuffer()), view=new DataView(bytes.buffer);
    const files=new Map();
    let pos=0;
    while(pos+30<=bytes.length && view.getUint32(pos,true)===0x04034b50) {
      const length=view.getUint32(pos+18,true), size=view.getUint16(pos+26,true);
      const start=pos+30+size;
      requireFormat(files.size<32 && size<=96 && length>0 && start+length<=bytes.length);
      const name=binary(bytes.subarray(pos+30,start));
      requireFormat(!files.has(name));
      files.set(name,bytes.subarray(start,start+length));
      pos=start+length;
    }
    // Rebuilding includes the central directory, paths, flags, sizes and CRCs.
    const copy=TaxPdf.zip(append=>{for(const [name,content] of files) append(name,content);});
    const check=new Uint8Array(await copy.arrayBuffer());
    requireFormat(check.length===bytes.length && check.every((b,i)=>b===bytes[i]));
    const keys=[...files.keys()];
    const ref=/^Federal\/001-K1-(\d{2})\.pdf$/.exec(keys[0]);
    requireFormat(ref && keys.at(-1)==="START.txt" &&
      keys.filter(k=>/-(CA)?K1-\d+\.pdf$/.test(k)).length===2);
    const state=files.get("California/001-CAK1-"+ref[1]+".pdf");
    requireFormat(state);
    return {federal:files.get(keys[0]),state,files,number:ref[1]};
  }
  function entries(home,kind,bytes) {
    const {originals,memberReceipts}=home.memberTemplates;
    const asset=originals[kind], original=atob(asset.bytes);
    const suffix=binary(bytes.subarray(asset.length));
    requireFormat(bytes.length>asset.length && suffix.length<=256*1024 &&
      binary(bytes.subarray(0,asset.length))===original);
    const objects=new Map();
    for(const part of suffix.split("\nendobj\n").slice(0,-1)) {
      const match=/^\n?(\d{1,6}) 0 obj\n/.exec(part);
      requireFormat(match && objects.size<512 && !objects.has(+match[1]));
      objects.set(+match[1],part.slice(match[0].length));
    }
    // Recover only known fields. Appearance numbers give the original write
    // order, including multi-widget parents. No general PDF syntax is accepted.
    const rows=[];
    for(const [key,field] of Object.entries(JSON.parse(atob(asset.plan)).fields)) {
      if(!objects.has(field.id)) continue;
      const [name,selected]=home.maps[kind][key], widget=field.widgets[0];
      const appearance=/ \/AP << \/N (?:<< \/\S+ )?(\d+) 0 R/.exec(objects.get(widget.id));
      requireFormat(appearance);
      let value=selected;
      if(!field.state) {
        const token=/ \/V <([a-f0-9]{2,1024})> /.exec(objects.get(field.id));
        requireFormat(token);
        const hex=token[1], wide=hex.startsWith("feff"), step=wide?4:2;
        value="";
        for(let i=wide?4:0;i<hex.length;i+=step) value+=String.fromCharCode(parseInt(hex.slice(i,i+step),16));
      }
      rows.push({key,name,value,order:+appearance[1]});
    }
    const data={originals,maps:home.maps,assembly:{memberReceipts},memberReceipts:true};
    const replay=TaxPdf.fill(data,kind,rows.sort((a,b)=>a.order-b.order));
    // The 16-byte revision ID is random. Compare all other bytes, including
    // every appearance, position, original form, dataset, and trailer offset.
    const stable=text=>text.replace(/<[a-f0-9]{32}>(?=\] >>\nstartxref\n\d+\n%%EOF\n$)/,"");
    requireFormat(stable(binary(replay.subarray(asset.length)))===stable(suffix));
    return Object.fromEntries(rows.map(row=>[row.key,row.value]));
  }
  // Read only bounded text operands from our one-page statement format. Values
  // are provisional until the same writer can reproduce every byte of the page.
  function supplement(packet,folder,kind,needed,position=2) {
    const paths=[...packet.files.keys()].filter(path=>path.includes("-"+kind+"-"));
    if(!needed && !paths.length) return null;
    const path=folder+"/"+String(position).padStart(3,"0")+"-"+kind+"-"+packet.number+".pdf";
    const bytes=packet.files.get(path);
    if(!needed || paths.length!==1 || !bytes || bytes.length>32768)
      throw new MemberError("Check the "+kind+" statement in this member’s filled ZIP.");
    const tokens=[];
    for(const [,hex] of binary(bytes).matchAll(/ Tm <([0-9a-f]{2,1024})> Tj ET\n/g)) {
      requireFormat(hex.length%2===0 && tokens.length<64);
      let text="";
      for(let j=0;j<hex.length;j+=2) text+=String.fromCharCode(parseInt(hex.slice(j,j+2),16));
      tokens.push(text);
    }
    function amount(label,cents=false) {
      const i=tokens.indexOf(label);
      const value=tokens[i+1]?.replaceAll(",","");
      requireFormat(i>=0 && (cents?/^\d{1,11}\.\d{2}$/:/^\d{1,11}$/).test(value));
      return Number(value.replace(".",""));
    }
    function verify(spec,form) {
      const expected=TaxPdf.statement(spec,form);
      if(expected.length!==bytes.length || expected.some((b,i)=>bytes[i]!==b))
        throw new MemberError("The "+kind+" statement differs. Check the member, LLC and amounts and regenerate both sets.");
    }
    return {amount,verify,tokens};
  }
  // Read the actual slots, not just their field names. When Statement A is
  // absent, AJ or X moves up. Only accept an ordered, gap-free set of codes.
  function box20(data,packet,us,person,i,ordinary,payment) {
    const {businessActivity:aj,obligations:x}=data.memberTemplates, {year,memberMatch}=data.assembly;
    const slots=[aj.first,aj.second,x.third];
    const markers=slots.map(([key])=>us[key]);
    const expected=[["Z*","STMT"],[aj.marker,aj.reference],[x.marker,x.reference]]
      .filter(([code])=>markers.includes(code));
    // PartnershipFiling.openItems requires AJ and the California receipts
    // statement for every completed member download in this workflow.
    if(!markers.includes(aj.marker) || slots.some(([key,ref],j)=>us[key]!==expected[j]?.[0] || us[ref]!==expected[j]?.[1]) ||
       markers.includes(x.marker)!==!!us.obligation)
      throw new MemberError("Check the box 20 statement codes and item K3 on this member’s K-1.");
    const get=(kind,marker)=>supplement(packet,"Federal",kind,markers.includes(marker),2+markers.indexOf(marker));
    const qbi=get(memberMatch.statement,"Z*"), activity=get(aj.member,aj.marker), obligation=get(x.member,x.marker);
    const gross=activity.amount("Aggregate business gross income or gain");
    if(gross<ordinary) throw new MemberError("Check the code AJ statement against K-1 box 1.");
    activity.verify(BusinessActivity.statement(year,aj,person,i,gross,ordinary,payment),"1065");
    let obligations=null;
    if(obligation) {
      const {tokens,amount}=obligation;
      const start=tokens.indexOf("Amount (USD)")+1, end=tokens.indexOf("Aggregate ending balance");
      const fail=()=>{throw new MemberError("Check each obligation on this member’s code X statement.");};
      if(!start || end<=start || (end-start)%2 || end-start>x.maxItems*2) fail();
      const items=[];
      for(let k=start;k<end;k+=2) {
        const [who,label,ref]=tokens[k].split(" · ");
        const type=Object.keys(x.types).find(key=>x.types[key]===label);
        const party=who==="Member"?"member":who==="Related person"?"related":null;
        items.push({party,type,ref,amount:amount(tokens[k])});
      }
      try { PartnerObligations.checkItems(x,items,memberCopy(memberMatch.federal,i)); }
      catch { fail(); }
      // Do not equate the recognized guarantees with the partner’s liability
      // share, or add either amount a second time to the outside basis.
      obligation.verify(PartnerObligations.statement(year,x,person,i,items),"1065");
      obligations=items.reduce((total,item)=>total+item.amount,0);
    }
    return {qbi,gross,obligations};
  }
  function statements(data,packet,us,ca,ordinary,addition,payment) {
    const {memberReceipts,qbiRows}=data.memberTemplates, {year,memberMatch:rule}=data.assembly;
    const company={name:ca.name,ein:ca.ein}, member={name:ca.member,ssn:ca.ssn};
    const i=Number(packet.number)-1;
    requireFormat(i>=0 && i<99);
    const {qbi,gross,obligations}=box20(data,packet,us,{company,members:{[i]:member}},i,ordinary,payment);
    if(qbi) {
      const trade=qbi.tokens.find(t=>t.startsWith("Trade or business · "))?.split(" · ");
      requireFormat(us.statement==="STMT" && trade?.length===3 && trade[1] && trade[2]);
      const amount=key=>qbi.amount(qbiRows.find(([id])=>id===key)[1]);
      const item={Ordinary:ordinary,Wages:amount("Wages"),Ubia:amount("Ubia")};
      qbi.verify(qbiStatement(year,qbiRows,{...company,activity:trade[1],product:trade[2]},member,item,i),"1065");
    }
    const markers=memberReceipts.columns.map(key=>ca[key]);
    if(!markers.every(value=>value===memberReceipts.marker))
      throw new MemberError("Check the line 20c statement references on the California K-1.");
    const details=supplement(packet,"California",rule.receipts,true);
    const cents=details.amount("Gross receipts less returns and allowances",true);
    const assembly={year,memberReceipts,annualTax:{memberExpense:rule.stateExpense}};
    const lines={[memberCopy(rule.california,i)]:addition?{[rule.stateExpense]:addition}:{}};
    const record={assembly,lines,memberReceipts:{[i]:cents}};
    details.verify(MemberReceipts.page(record,{company,members:{[i]:member}},i),"568");
    return {receipts:cents,gross,obligations};
  }
  function eligible(data,i) {
    const rules=data.assembly.memberMatch;
    return rules?.method==="positive-ordinary-statements-v5" && !!data.memberTemplates &&
      data.memberEarnings[i]>0 && data.lines.E["P"+"ABCD"[i]+rules.scheduleE]>0;
  }
  async function compare(data,i,ssn,file) {
    const rules=data.assembly.memberMatch;
    requireFormat(eligible(data,i));
    const packet=await archive(file), {federal,state}=packet;
    const us=entries(data,rules.federal,federal), ca=entries(data,rules.california,state);
    if(!/^\d{9}$/.test(ssn) || ssn!==us.ssn || ssn!==ca.ssn)
      throw new MemberError("Check the selected filer and the recipient on both K-1s.");
    if(!ca.name || us.company?.split("\n")[0]!==ca.name || us.ein!==displayEin(ca.ein) ||
        us.member?.split("\n")[0]!==ca.member)
      throw new MemberError("Check the LLC and member identities on the two K-1s.");
    // Without a reviewed service split the whole nonpassive amount must
    // be box 1. Box 14A is separate evidence, never another income item.
    const scheduled=data.lines.E["P"+"ABCD"[i]+rules.scheduleE];
    const {Ordinary,Payment}=data.serviceShares[i]??{Ordinary:scheduled,Payment:0};
    const total=Ordinary+Payment;
    const addition=data.annualShares[i]??0, gross=data.memberGross[i];
    const matches=(row,key,n)=>row[key]===String(n) || (n===0 && row[key]===undefined);
    if(!matches(us,rules.ordinary,Ordinary) || !matches(us,rules.services,Payment) ||
       !matches(us,rules.capital,0) || !matches(us,rules.total,Payment) || !matches(us,rules.earnings,data.memberEarnings[i]) ||
       us.codeA!=="A" || (gross!==undefined && (us.codeC!=="C" || !matches(us,rules.gross,gross))) ||
       !matches(ca,"1b",Ordinary) || !matches(ca,rules.adjustment,addition) ||
       !matches(ca,rules.stateIncome,Ordinary+addition) || !matches(ca,"18cc",addition) ||
       !matches(ca,rules.stateExpense,addition) || !["4ab","4ad","4cb","4cd"].every(k=>matches(ca,k,Payment)) ||
       scheduled!==total || total!==data.memberEarnings[i] ||
       (data.linkedQbi && (us.codeZ!=="Z*" || us.statement!=="STMT")))
      throw new MemberError("The K-1 entries differ. Recheck the final LLC records, repeat the member import and download a new household kit.");
    let distribution;
    try {
      distribution=MemberBasis.read(rules.distributions,us,ca,Ordinary,addition);
      if(distribution?.code==="A" && Payment) throw Error();
    } catch {
      throw new MemberError("Check box 19, cash contributions, withdrawals and debt changes on both K-1s. Regenerate inconsistent copies.");
    }
    return {name:ca.name,ein:ca.ein,distribution,...statements(data,packet,us,ca,Ordinary,addition,Payment)};
  }
  function mount(box,data,filers,shares,put,hide,money,minimum,filing) {
    const rows=[];
    if(!shares.some((_,i)=>eligible(data,i))) return null;
    put(box,"h3","Match LLC member copies");
    put(box,"p","Optional. Enter the filer's SSN above, then choose the filled ZIP for that member from each LLC. Leave the partnership name and EIN blank to fill them here. Files stay on this device.");
    put(box,"p","Compare the latest K-1s and statements yourself. This checks selected fields only and cannot tell if the LLC issued a correction. It never changes the amounts from TaxPrep.");
    shares.forEach(({inputs},i)=>{
      if(!eligible(data,i)) return;
      const [alias,filer]=data.owners[i].split(":"), id=filers[filer].inputs.ssn;
      const title=alias+" · "+filer;
      const group=put(box,"fieldset","");
      put(inputs.name.closest("fieldset"),"small","Or use Match LLC member copies below.").style.gridColumn="1 / -1";
      put(group,"legend",title);
      const file=put(put(group,"label","Filled member ZIP"),"input","");
      file.type="file"; file.accept=".zip";
      const status=put(group,"p","");
      status.setAttribute("role","status");
      const basis=put(group,"div","");
      const label=put(group,"label","I checked the LLC name, EIN, recipient, amounts and statements against the latest copies.");
      const accept=put(label,"input","");accept.type="checkbox";
      const manual=put(group,"button","Clear match and enter manually");manual.type="button";
      let revision=0, match, required=false, covered;
      function clear() {
        filing?.clear(alias);
        revision++;
        if(match) {
          minimum?.memberReceipt(i,null);
          inputs.name.value=inputs.ein.value="";
          inputs.name.readOnly=inputs.ein.readOnly=false;
        }
        required=false;match=null;file.value="";status.textContent="";
        covered=null;basis.replaceChildren();basis.hidden=true;
        accept.disabled=accept.checked=false;label.hidden=manual.hidden=true;
      }
      clear();
      accept.oninput=()=>minimum?.memberReceipt(i,accept.checked && (!covered || covered())?match?.receipts:null);
      manual.onclick=()=>{hide();clear();};
      id.addEventListener("input",()=>{
        if(!required) return;
        clear();
        status.textContent="Recipient changed. Choose the member ZIP again or enter the partnership manually.";
      });
      file.onchange=async()=>{
        const selected=file.files[0];
        if(!selected) return;
        hide();clear();
        const version=revision, ssn=id.value;
        required=true;manual.hidden=false;
        status.textContent="Checking both K-1s…";
        try {
          if(!/^\d{9}$/.test(ssn)) throw new MemberError("Enter the selected filer's SSN first, then choose the ZIP again.");
          const result=await compare(data,i,ssn,selected);
          if(version!==revision) return;
          if(ssn!==id.value || ["name","ein"].some(k=>inputs[k].value && inputs[k].value.trim()!==result[k]))
            throw new MemberError("The identity fields differ. Check the recipient and partnership before replacing any entries.");
          match={...result,ssn};
          for(const k of ["name","ein"]) {inputs[k].value=result[k];inputs[k].readOnly=true;}
          status.textContent=result.name+" · EIN ending "+result.ein.slice(-4)+" · Schedule E "+
            money(data.lines.E["P"+"ABCD"[i]+data.assembly.memberMatch.scheduleE])+
            " · California addition "+money(data.annualShares[i]??0)+
            " · Code AJ gross income "+money(result.gross)+
            (result.obligations===null?"":" · Code X ending obligations "+money(result.obligations))+
            " · California gross receipts "+money(result.receipts/100)+
            ". Confirm to use the California receipts for the minimum tax review."+
            " Check both K-1s and compare code AJ with the business records separately from box 14C."+
            (result.obligations===null?"":" Check code X against the agreements. Do not add it to debt again.");
          if(result.distribution) {
            basis.hidden=false;
            covered=MemberBasis.mount(basis,data.assembly.memberMatch.distributions,result.distribution,put,money,blocked=>{
              accept.checked=false;
              accept.disabled=blocked;
              minimum?.memberReceipt(i,null);
            });
          }
          label.hidden=false;
        } catch(error) {
          if(version!==revision) return;
          status.textContent=error instanceof MemberError
            ?error.message:"Cannot match this file. Choose an unchanged filled ZIP for one member from the LLC guide.";
        }
      };
      rows.push({clear,verify(){
        if(covered && !covered()) throw new MemberError("Finish the distribution and outside basis review for "+title+".");
        if(required && (!match || !accept.checked || match.ssn!==id.value ||
           match.name!==inputs.name.value || match.ein!==inputs.ein.value))
          throw new MemberError("Finish the K-1 check for "+title+" or clear the match to enter manually.");
      }});
    });
    return {clear:()=>rows.forEach(r=>r.clear()),verify:()=>rows.forEach(r=>r.verify())};
  }
  return {compare,mount};
})();

// Receiving a member ZIP does not establish that either agency received a
// return. Ask once per entity, even when both filers received a K-1.
const MemberFiling=(()=>{
  function groups(data) {
    const result=new Map();
    data.owners.forEach((owner,i)=>{
      const [alias,filer]=owner.split(":");
      if(!alias || !["primary","spouse"].includes(filer) || filer==="spouse" && !data.joint)
        throw Error("Check the partner on Schedule E.");
      if(!result.has(alias)) result.set(alias,[]);
      result.get(alias).push({filer,row:"P"+"ABCD"[i]});
    });
    return [...result];
  }
  function validate(data,answers) {
    const policy=data.assembly.memberFiling, entities=groups(data);
    if(policy?.method!=="consistent-llc-k1-v1" || policy.statement!=="CA540-568" ||
       !Array.isArray(answers) || answers.length!==entities.length)
      throw Error("Check each partnership’s filing status in step 3.");
    return entities.map(([alias,rows],i)=>{
      const answer=answers[i];
      if(answer?.alias!==alias || !["filed","pending568"].includes(answer.status))
        throw Error(alias+" · "+message(answer?.status));
      return {rows,pending:answer.status==="pending568"};
    });
  }
  function message(status) {
    if(status==="pending568") return "Include the generated Form 568 statement with Form 540. Recheck before signing.";
    if(status==="filed") return "No unfiled LLC statement will be included.";
    if(status==="federal") return "Stop and check federal Form 8082 and the California member instructions before proceeding.";
    if(status==="different") return "Stop. Resolve missing or different K-1 items first. Check Form 8082 and California disclosure requirements.";
    return "Confirm both filing statuses and the latest K-1s with the partnership.";
  }
  function mount(box,data,filers,shares,put) {
    if(!shares.length) return;
    const policy=data.assembly.memberFiling;
    put(box,"h3","Has each partnership filed?");
    put(box,"p","Ask each partnership before filing your return. A K-1 or a downloaded ZIP alone cannot confirm filing. Choose a filed option only if you have both current K-1s and your return treats every item consistently, including attachments.");
    const fields=new Map();
    for(const [alias,rows] of groups(data)) {
      const label=put(box,"label",alias+" · "+rows.map(r=>r.filer).join(" and "));
      const field=put(label,"select","");
      field.autocomplete="off";
      for(const [key,title] of [["","Choose…"],["filed","Filed both · K-1s agree"],
        ["pending568","Filed 1065 only · 568 unfiled · K-1s agree"],
        ["federal","1065 unfiled"],["different","Missing, inconsistent or uncertain"]])
        put(field,"option",title).value=key;
      const note=put(box,"p","");
      note.setAttribute("role","status");
      field.oninput=()=>note.textContent=message(field.value);
      const clear=()=>{field.value="";note.textContent="";};
      fields.set(alias,{field,clear});
    }
    shares.forEach(({inputs},i)=>{
      const [alias,filer]=data.owners[i].split(":");
      const adult=filers[filer].inputs;
      for(const input of [inputs.name,inputs.ein,adult.ssn,adult.first,adult.middle,adult.last])
        input.addEventListener("input",fields.get(alias).clear);
    });
    for(const [text,url] of [["Federal partner instructions",policy.federal],["California member instructions",policy.california]]) {
      const link=put(box,"a",text+" ↗");
      link.href=url;link.rel="noreferrer noopener";link.target="_blank";
    }
    return {
      clear(alias){for(const [key,item] of fields) if(!alias || alias===key) item.clear();},
      read(){
        const answers=Array.from(fields,([alias,{field}])=>({alias,status:field.value}));
        validate(data,answers);
        return answers;
      }
    };
  }
  function pages(data,docs) {
    if(data.business || !data.owners.length || !docs.CA540.some(v=>v.key==="ssn")) return [];
    const entities=validate(data,data.entityFilings);
    if(!entities.some(e=>e.pending)) return [];
    const read=(form,key)=>{
      const entries=docs[form].filter(r=>r.key===key);
      if(entries.length!==1 || !entries[0].value.trim()) throw Error("Check the member statement identity.");
      return entries[0].value;
    };
    const year=data.assembly.year, primary=read("CA540","repeatName"), id=read("CA540","ssn");
    if(id!==read("CA540","repeatSsn") || id!==dashed(read("1040","ssn")))
      throw Error("Check household IDs for the member statement.");
    const member=filer=>filer==="primary"?primary:
      read("1040","spouseFirst")+" "+read("1040","spouseLast");
    const seen=new Set(), pages=[];
    for(const [i,{rows,pending}] of entities.entries()) {
      const entity=row=>[read("E",row+"name"),read("E",row+"ein")];
      const [name,ein]=entity(rows[0].row);
      if(seen.has(ein) || !/^\d{2}-\d{7}$/.test(ein) || rows.some(({row})=>{
        const [n,e]=entity(row);
        return n!==name || e!==ein;
      })) throw Error("Check the Schedule E partnerships for the member statement.");
      seen.add(ein);
      if(!pending) continue;
      pages.push({id:data.assembly.memberFiling.statement+"-"+String(i+1).padStart(2,"0"),year,
        title:"Unfiled LLC return",subtitle:"Form 540 · Schedule K-1 (568) · Member statement",
        memberFiling:true,identified:true,rows:[],details:[
          "Taxpayer   "+primary+"   ·   "+id,
          ...rows.map(({filer})=>"Member   "+member(filer)),
          "LLC   "+name,"FEIN   "+ein,
          "As of the filing of this return, the LLC has not filed its "+year+" California Form 568."
        ]});
    }
    return pages;
  }
  return {mount,pages};
})();
