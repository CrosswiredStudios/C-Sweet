// Read data exports only. Never open embedded files, follow <f> references,
// attach external nodes to the page, or display values from the selected file.
const OriginalForms=(()=>{
  const ns="http://ns.adobe.com/xfdf/";
  function read(xml) {
    function require(ok) {if(!ok) throw Error("Choose an unmodified UTF-8 XFDF data export from a single saved form.");}
    require(xml.length<=1048576 && !/<!|<\?(?!xml\s)/i.test(xml));
    const root=new DOMParser().parseFromString(xml,"application/xml").documentElement;
    const named=(node,name)=>node.namespaceURI===ns && node.localName===name;
    require(named(root,"xfdf"));
    const groups=Array.from(root.children).filter(n=>named(n,"fields"));
    require(groups.length===1 && Array.from(root.children).every(n=>["fields","f","ids"].some(k=>named(n,k))));
    const values=new Map();
    function walk(parent,prefix,depth) {
      require(depth<=12);
      for(const field of parent.children) {
        const part=field.getAttribute("name");
        require(named(field,"field") && part && part.length<=512);
        const name=prefix+part, first=field.firstElementChild;
        if(!first || named(first,"value")) {
          require(!values.has(name) && values.size<5000);
          require(first ? !first.childElementCount && field.childElementCount===1 : !field.textContent.trim());
          values.set(name,first?.textContent || "");
        } else walk(field,name+".",depth+1);
      }
    }
    walk(groups[0],"",1);
    require(values.size);
    return values;
  }
  function compare(doc,entries,plan,xml) {
    if(xml===xfdf(doc,entries)) throw Error("This is identical to the original import file. Export fresh data from the PDF you saved.");
    const saved=read(xml), missing=[], changed=[];
    for(const {key,name,value} of entries) {
      if(!saved.has(name) || saved.get(name)==="") missing.push(key);
      else {
        // Some editors return the PDF /Opt index instead of its display label.
        // Use only the compiled button state for this field and selected option.
        const actual=saved.get(name).replace(/\r\n?/g,"\n"), state=plan.fields[key].state;
        const index=state && /^\/\d+$/.test(state) && !/^\d+$/.test(value) && actual===state.slice(1);
        if(!index && actual!==value.replace(/\r\n?/g,"\n")) changed.push(key);
      }
      saved.delete(name);
    }
    const extra=[...saved.values()].filter(v=>v!=="" && v!=="Off").length;
    const matches=entries.length-missing.length-changed.length;
    const messages=[doc+" · "+matches+" of "+entries.length+" expected values match."];
    if(missing.length) messages.push("Missing or blank · "+missing.join(", ")+".");
    if(changed.length) messages.push("Different · "+changed.join(", ")+". Check formatting and checkbox codes in the saved PDF.");
    if(extra) messages.push(extra+" additional populated fields need manual review.");
    messages.push("Verify the taxpayer, printed pages, selections and any other entries separately.");
    return messages.join(" ");
  }
  function supporting(box,data,docs,attachments,put,download) {
    const panel=put(box,"details","");
    panel.id="supportingSheets";
    put(panel,"summary","Prepare supporting statements");
    put(panel,"p","Check the completed originals and every statement before continuing. This download includes supporting pages only. It does not sign, file, issue a K-1 or include any separate notices.");
    const pending=PartnershipFiling.openItems(data,docs,true);
    const choice=put(put(panel,"label","Who is this set for?"),"select","");
    choice.autocomplete="off";
    put(choice,"option","Choose a destination").value="";
    for(const id of data.assembly.supportingSheets.returns)
      put(choice,"option",(id==="1065"?"Form 1065":"Form 568")+" · All members").value=id;
    data.members.forEach((alias,i)=>put(choice,"option","Member "+(i+1)+" · "+alias+" · Both K-1s").value=memberCopy("K1",i));
    const message=put(panel,"p","");
    message.setAttribute("aria-live","polite");
    const confirm=text=>{
      const field=put(put(panel,"label",text),"input","");
      field.type="checkbox";field.autocomplete="off";
      return field;
    };
    const compared=confirm("I compared names, IDs, amounts, codes and required statements with the final forms.");
    const authorized=confirm("I verified the destination and may prepare these unencrypted pages for it.");
    const save=put(panel,"button","Save supporting statements");
    const outstanding=()=>!choice.value || Object.entries(pending).some(([id,items])=>
      (id===choice.value || choice.value.startsWith("K1-")) && items.length>0);
    const refresh=()=>save.disabled=outstanding() || !compared.checked || !authorized.checked;
    function reset(){
      compared.checked=authorized.checked=false;
      compared.disabled=authorized.disabled=outstanding();
      message.textContent=!choice.value?"":outstanding()?"Finish the outstanding items below for this selection.":
        choice.value.startsWith("K1-")?"Only this member’s statements are included. Match them to both completed K-1s.":
        "Includes private information for all members. Keep this set with the LLC return.";
      refresh();
    }
    choice.onchange=reset;
    compared.onchange=authorized.onchange=refresh;
    reset();
    save.onclick=()=>{
      if(!box.contains(panel) || save.disabled) return;
      const request={destination:choice.value,compared:compared.checked,authorized:authorized.checked};
      download(data.assembly.year+"-"+choice.value+"-statements.zip",()=>TaxPdf.supporting(data,docs,attachments,request));
      reset();
    };
  }

  function mount(box,data,docs,retain,attachments,identified,sets,put,download) {
    put(box,"h3","Complete the agency originals");
    put(box,"p","Extract each ZIP into its own private folder. Open START.txt for the order and page selection. Each form has a blank agency PDF and a matching data file. Fill by hand or import with a compatible desktop editor. Save new copies.");
    put(box,"strong",identified?"Unencrypted files include your private entries.":"Identity omitted. Add it in step 3 or complete the originals by hand.");
    if(data.business) put(box,"p","The originals ZIP includes all members and review statements. To prepare separate attachments, complete the LLC and member details and review all outstanding entries.");
    if(sets.copy) put(box,"p","California includes a federal reference set. Attach a copy of the final federal return with any changes.");
    for(const [region,label] of [["US","federal"],["CA","California"]]) {
      const button=put(box,"button","Save "+label+" originals and data");
      button.dataset.region=region;
      button.onclick=()=>download(data.assembly.year+"-"+(data.business?"LLC":"personal")+"-"+region+"-originals.zip",
        ()=>TaxPdf.originals(data,docs,retain,attachments,region,identified));
    }
    const check=put(box,"details","");
    check.id="compareSaved";
    put(check,"summary","Compare a saved form with your entries");
    put(check,"p","If your editor can export form data, reopen your saved PDF and export an XFDF file. Choose the matching form and member or rental below. This check runs locally, compares exact field values and cannot verify printed appearance or filing eligibility.");
    const fields=put(check,"fieldset","");
    const select=put(put(fields,"label","Expected form"),"select","");
    const available=new Map();
    for(const {doc,entries,plan,spec} of [...sets.federal,...sets.california.slice(0,sets.stateCount)]) {
      if(spec || !entries.length) continue;
      put(select,"option",doc).value=doc;
      available.set(doc,{entries,plan});
    }
    const file=put(put(fields,"label","Data exported from saved PDF"),"input","");
    file.type="file";
    file.accept=".xfdf";
    const status=put(check,"p","");
    status.setAttribute("role","status");
    let version=0;
    select.onchange=()=>{version++;file.value="";status.textContent="";};
    file.onchange=async()=>{
      const current=++version, doc=select.value, chosen=file.files[0];
      file.value="";
      status.textContent="";
      if(!chosen) return;
      if(chosen.size>1048576 || !/\.xfdf$/i.test(chosen.name)) {
        status.textContent="Choose one XFDF file up to 1 MiB.";
        return;
      }
      let xml;
      try {xml=new TextDecoder("utf-8",{fatal:true}).decode(await chosen.arrayBuffer());}
      catch {if(version===current) status.textContent="Cannot read this export as UTF-8.";return;}
      if(version!==current || !box.contains(file)) return;
      const {entries,plan}=available.get(doc);
      try {status.textContent=compare(doc,entries,plan,xml);}
      catch(error) {status.textContent=error.message;}
    };
    if(data.business && identified && attachments.length) supporting(box,data,docs,attachments,put,download);
  }
  return {mount};
})();
