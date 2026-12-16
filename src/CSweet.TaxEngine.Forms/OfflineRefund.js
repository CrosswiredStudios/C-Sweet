// Optional, file-only export. This module receives a completed review, never
// changes it, and never puts bank entries into the transferable field data.
const TaxRefund = (() => {
  const regions=["federal","california"];
  function value(rows,key) {
    const matches=rows.filter(e=>e.key===key);
    if(matches.length>1) throw Error("Review the duplicate refund field.");
    return matches[0]?.value;
  }
  function balance(data,docs,rule) {
    const rows=docs[rule.main], lines=data.lines[rule.main];
    const money=key=>{
      const v=value(rows,key)??"0";
      if(!/^(0|[1-9][0-9]*)$/.test(v) || !Number.isSafeInteger(Number(v))) throw Error("Check the refund lines.");
      return Number(v);
    };
    const refund=money(rule.refund), available=lines[rule.over]||0;
    if(!value(rows,"ssn") || !value(rows,"first") || !value(rows,"last") ||
        (data.joint && (!value(rows,"spouseSsn") || !value(rows,"spouseFirst") || !value(rows,"spouseLast"))))
      throw Error("Complete each filer’s identity before requesting direct deposit.");
    if(rule.main==="CA540" && (lines["112"] || value(rows,"112")!==undefined)) {
      TaxPayments.balances(data,docs);
      if(refund!==(lines[rule.refund]||0)) throw Error("Verify the refund after Form 540 charges.");
      return refund;
    }
    if(money(rule.over)!==available || (lines[rule.refund]||0)+(lines[rule.credit]||0)!==available ||
        (lines[rule.credit]!==undefined && lines[rule.credit]!==money(rule.credit)) ||
        refund+money(rule.credit)!==available)
      throw Error("Verify the refund after amounts applied to next year.");
    return refund;
  }

  function account(row,policy,seen) {
    const {route,number,type,amount}=row;
    if(typeof route!=="string" || !/^[0-9]{9}$/.test(route) ||
        !policy.routingRanges.some(([a,b])=>+route.slice(0,2)>=a && +route.slice(0,2)<=b) ||
        [...route].reduce((sum,c,i)=>sum+Number(c)*[3,7,1][i%3],0)%10)
      throw Error("Check the nine-digit ACH routing number with your bank.");
    if(typeof number!=="string" || number.length>policy.accountLength ||
        !/^[A-Za-z0-9-]+$/.test(number) || !/[A-Za-z0-9]/.test(number))
      throw Error("Use only account letters, digits and hyphens, up to "+policy.accountLength+" characters.");
    if(route!==row.repeatRoute || number!==row.repeatNumber)
      throw Error("The two entries must match exactly.");
    if(type!=="checking" && type!=="savings") throw Error("Select checking or savings.");
    if(!Number.isSafeInteger(amount) || amount<policy.minimum)
      throw Error("Enter a positive whole-dollar deposit for every account.");
    const key=route+"-"+number.toUpperCase().replaceAll("-","");
    if(seen.has(key)) throw Error("Use different accounts for a split refund.");
    seen.add(key);
  }

  function project(data,docs,retain,request) {
    const policy=data.assembly?.deposit;
    if(!policy || data.business || request.confirmed!==true)
      throw Error("Confirm the deposit instructions for this personal return.");
    const sets=TaxPdf.printSets(data,docs,retain);
    const forms={...docs}, lines={...data.lines}, originals={...data.originals};
    let active=false;
    for(const region of regions) {
      const rule=policy[region], rows=request[region];
      const refund=balance(data,docs,rule);
      if(!Array.isArray(rows) || rows.length>rule.count || (rows.length && !refund))
        throw Error("Check the available refund and number of accounts.");
      if(!rows.length) continue;
      const seen=new Set();
      rows.forEach(row=>account(row,policy,seen));
      if(rows.reduce((total,r)=>total+r.amount,0)!==refund)
        throw Error("The deposits must add up to the remaining refund.");
      active=true;
      const target=rule.split && rows.length>1 ? rule.split : rule.main;
      function add(kind,key,entry) {
        const [name,option]=data.maps[kind][key];
        if(forms[kind].some(row=>row.name===name)) throw Error("Review the duplicate deposit entry.");
        forms[kind].push({key,name,value:option||String(entry)});
      }
      forms[rule.main]=[...docs[rule.main]];
      if(target!==rule.main) {
        if(!data.splitOriginal?.bytes || forms[target]) throw Error("Get a fresh return with the split deposit form.");
        const main=docs[rule.main];
        const name=prefix=>value(main,prefix?"spouseFirst":"first")+" "+value(main,prefix?"spouseLast":"last");
        const ssn=value(main,"ssn");
        if(!/^[0-9]{9}$/.test(ssn)) throw Error("Check the filer identity.");
        forms[target]=[];
        lines[target]={total:refund};
        originals[target]=data.splitOriginal;
        add(rule.main,"split");
        add(target,"year",String(data.assembly.year).slice(-2));
        add(target,"names",name(false)+(data.joint?" & "+name(true):""));
        add(target,"ssn",ssn.slice(0,3)+"-"+ssn.slice(3,5)+"-"+ssn.slice(5));
        add(target,"total",refund);
      }
      rows.forEach((row,i)=>{
        const slot=String(i+1);
        if(target!==rule.main || !rule.split) add(target,"deposit"+slot,row.amount);
        add(target,"route"+slot,row.route);
        add(target,row.type+slot);
        add(target,"account"+slot,row.number);
      });
    }
    if(!active) throw Error("Select at least one refund for direct deposit.");
    const source={...data,lines,originals};
    const result=TaxPdf.printSets(source,forms,retain);
    if(request.federal.length && result.copy && request.copyConfirmed!==true)
      throw Error("Confirm the federal bank details in the California attachment.");
    if(result.copy!==(sets.copy || request.federal.length>1))
      throw Error("Check the federal attachment decision before printing.");
    return {source,forms,sets:result};
  }

  function assemble(data,docs,retain,request) {
    return project(data,docs,retain,request).sets;
  }

  // Keep the bank entries inside this call. Never pass them back into the
  // shared review, XFDF, payment slips or the standard prepared download.
  function originals(data,docs,retain,request) {
    if(request.editable!==true || data.assembly.deposit?.editable!=="private-originals-v1")
      throw Error("Confirm saving bank details in editable agency PDFs.");
    const built=project(data,docs,retain,request);
    return TaxPdf.prepared(built.source,built.forms,retain,[],{
      destination:"private-refund",compared:request.confirmed,authorized:request.editable,
      copyConfirmed:request.copyConfirmed
    });
  }

  function mount(box,data,docs,retain,sets,put,money,download) {
    if(data.business || !data.assembly?.deposit) return;
    const policy=data.assembly.deposit, panels={};
    const totals=Object.fromEntries(regions.map(k=>[k,balance(data,docs,policy[k])]));
    if(!regions.some(k=>totals[k]>=policy.minimum)) return;
    if(location.protocol!=="file:" || window.top!==window.self) {
      put(box,"p","Direct deposit entry is available only in the extracted local file. You can also enter instructions on the official forms.");
      return;
    }
    const section=put(box,"details","");
    put(section,"summary","Optional direct deposit · private downloads");
    put(section,"p","Use your own U.S. checking or savings accounts. Confirm ACH details and joint refund acceptance with your bank. Enter no bank passwords or PINs. Leave an option blank to handle that refund separately.");
    put(section,"p","These separate, unencrypted downloads include bank details. Use the print copies for review, or save both filled returns with the deposit entries on the original forms. Check every digit privately. Neither option sends a return or requests a payment.");
    function field(parent,label,tag="input") {
      const holder=put(parent,"label",label);
      const control=put(holder,tag,"");
      control.autocomplete="off";
      control.spellcheck=false;
      return control;
    }
    function select(parent,label,choices) {
      const choice=field(parent,label,"select");
      for(const [key,title] of choices) put(choice,"option",title).value=key;
      return choice;
    }
    function erase(node) {
      for(const el of node.querySelectorAll("input,select")) {
        if(el.type==="checkbox") el.checked=false;
        else el.value="";
      }
    }
    function accountFields(parent,region,index,remaining) {
      const group=put(parent,"fieldset","");
      put(group,"legend",region+" · Account "+(index+1));
      const type=select(group,"Account type",[["","Select type"],["checking","Checking"],["savings","Savings"]]);
      const inputs={};
      for(const [key,title] of [["route","Routing number"],["repeatRoute","Repeat routing number"],
                                ["number","Account number"],["repeatNumber","Repeat account number"]]) {
        const input=field(group,title);
        input.type="password";
        input.autocomplete="new-password";
        input.setAttribute("autocapitalize","off");
        if(key.toLowerCase().includes("route")) input.inputMode="numeric";
        inputs[key]=input;
      }
      let amount;
      if(!remaining) {
        amount=field(group,"Whole dollars");
        amount.inputMode="numeric";
      }
      return {
        amount:()=>!amount ? null : /^[1-9][0-9]*$/.test(amount.value)?Number(amount.value):NaN,
        read:dollars=>({type:type.value,amount:dollars,...Object.fromEntries(
          Object.entries(inputs).map(([key,el])=>[key,el.value]))})
      };
    }
    for(const region of regions) {
      const available=totals[region];
      if(available<policy.minimum) continue;
      const title=region==="federal"?"Federal":"California";
      const panel=put(section,"div","");
      const options=[["","No instructions here"]];
      for(let n=1;n<=policy[region].count && n*policy.minimum<=available;n++)
        options.push([String(n),n===1?"One account":"Split across "+n+" accounts"]);
      const count=select(panel,title+" refund · "+money(available),options);
      count.id="deposit-"+region;
      const fields=put(panel,"div","");
      const info=put(panel,"p","");
      info.setAttribute("aria-live","polite");
      let accounts=[];
      function amounts() {
        const values=accounts.map(row=>row.amount());
        if(values.length) values[values.length-1]=available-values.slice(0,-1).reduce((a,b)=>a+b,0);
        return values;
      }
      function update() {
        const values=amounts();
        info.textContent=!values.length?"":values.every(n=>Number.isSafeInteger(n) && n>=policy.minimum)
          ? title+" · "+values.map((n,i)=>"Account "+(i+1)+" receives "+money(n)).join(" · ")+
            (values.length>1?" The last account receives the remainder.":"")
          : "Set the earlier amounts so every account receives at least "+money(policy.minimum)+".";
      }
      count.onchange=()=>{
        erase(fields);
        fields.replaceChildren();
        accounts=Array.from({length:Number(count.value)},(_,i)=>accountFields(fields,title,i,i+1===Number(count.value)));
        update();
        invalidate();
      };
      fields.oninput=update;
      panels[region]={count,read:()=>amounts().map((n,i)=>accounts[i].read(n))};
    }
    const split=put(section,"p","");
    const copy=field(section,"I agree to include the federal account instructions in the federal copy attached to California.");
    copy.type="checkbox";
    const confirm=field(section,"I verified the numbers, account ownership and amounts. Each account can accept the deposit. No injured spouse allocation or special deposit instructions apply. I can keep these unencrypted files private.");
    confirm.type="checkbox";
    const message=put(section,"p","");
    message.setAttribute("role","alert");
    const save=put(section,"button","Save private print copies (.zip)");
    const editable=field(section,"I reviewed the returns and authorize including bank details in the editable federal and California forms where applicable. I will keep this ZIP private.");
    editable.type="checkbox";
    const filled=put(section,"button","Save both filled returns with direct deposit (.zip)");
    const clear=put(section,"button","Clear deposit details");
    clear.className="clear";
    function invalidate() {
      editable.checked=false;
      confirm.checked=false;
      copy.checked=false;
      const federal=Number(panels.federal?.count.value||0);
      split.textContent=federal>1?"This adds Form 8888 to both sets. Verify both filers agree on a joint return. The final account may receive the entire federal refund.":"";
      copy.parentElement.hidden=!(federal && (sets.copy || federal>1));
      message.textContent="";
    }
    function reset() {
      erase(section);
      for(const panel of Object.values(panels)) panel.count.onchange();
      invalidate();
    }
    section.addEventListener("input",e=>{
      if(e.target!==confirm && e.target!==copy && e.target!==editable) invalidate();
      else if(e.target!==editable) {editable.checked=false;message.textContent="";}
      else message.textContent="";
    });
    section.addEventListener("toggle",()=>{if(!section.open) reset();});
    clear.onclick=reset;
    function exportRefund(withOriginals) {
      if(!box.contains(section) || !section.open) return;
      try {
        const request={
          federal:panels.federal?.read()||[],california:panels.california?.read()||[],
          confirmed:confirm.checked,copyConfirmed:copy.checked,editable:editable.checked
        };
        const file=withOriginals ? originals(data,docs,retain,request) :
          TaxPdf.privateBundle(data,assemble(data,docs,retain,request));
        const name=withOriginals?"-private-filled.zip":"-private-print.zip";
        download(data.assembly.year+name,()=>file);
        reset();
        message.textContent="Deposit fields cleared. Check the private download and every account entry before use.";
      } catch(error) {
        message.textContent=error.message;
      }
    }
    save.onclick=()=>exportRefund(false);
    filled.onclick=()=>exportRefund(true);
    invalidate();
    return reset;
  }
  return {assemble,originals,mount};
})();
