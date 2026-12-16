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
  function destination(box,data,docs,retain,attachments,put,download,notice,sheetsOnly=false) {
    const panel=put(box,sheetsOnly?"details":"div","");
    panel.id=sheetsOnly?"supportingSheets":"preparedReturns";
    if(sheetsOnly) {
      put(panel,"summary","Prepare supporting statements");
      put(panel,"p","Use this if the originals are already complete. Only the statements are included.");
    } else {
      put(panel,"h3","Save filled forms");
      put(panel,"p","Open START.txt after extracting the ZIP. The editable agency PDFs are filled in order. Check every page before signing. No file import is needed.");
      put(panel,"p",data.business?
        "Includes the matching statements. Check the electronic filing requirements for each return. California requires an authorized electronic channel unless an applicable waiver is confirmed.":
        "Attach the W-2s separately. Complete any applicable IP PINs by hand. This download omits bank details. For direct deposit, use the separate private download below instead.");
    }
    const pending=data.business?PartnershipFiling.openItems(data,docs,true):{};
    const choice=data.business?put(put(panel,"label","Who is this set for?"),"select",""):null;
    if(choice) {
      choice.autocomplete="off";
      if(sheetsOnly) {
        put(choice,"option","Choose a destination").value="";
        for(const id of data.assembly.supportingSheets.returns)
          put(choice,"option",(id==="1065"?"Form 1065":"Form 568")+" · All members").value=id;
      } else put(choice,"option","LLC · Both returns and all members").value="LLC";
      data.members.forEach((alias,i)=>put(choice,"option","Member "+(i+1)+" · "+alias+" · Both K-1s").value=memberCopy("K1",i));
    }
    const selected=()=>choice?.value??"personal";
    const message=put(panel,"p","");
    message.setAttribute("aria-live","polite");
    const confirm=text=>{
      const field=put(put(panel,"label",text),"input","");
      field.type="checkbox";field.autocomplete="off";
      return field;
    };
    const compared=confirm(sheetsOnly?"I compared names, IDs, amounts, codes and required statements with the final forms.":
      "I checked the identities, amounts and attachments against my records.");
    const authorized=confirm("I verified the destination and may save these private, unencrypted files.");
    const save=put(panel,"button","");
    const outstanding=()=>!selected() || Object.entries(pending).some(([id,items])=>
      (!sheetsOnly || id===selected() || selected().startsWith("K1-")) && items.length>0);
    let revision=0,input,status;
    function invalidate(){
      revision++;
      if(!input) return;
      input.value="";
      status.textContent="";
    }
    const refresh=()=>{
      invalidate();
      save.disabled=outstanding() || !compared.checked || !authorized.checked;
      if(input) input.disabled=save.disabled;
    };
    function reset(){
      const member=selected().startsWith("K1-");
      save.textContent=sheetsOnly?"Save supporting statements":member?"Save this member’s K-1s and statements":"Save both filled returns";
      compared.checked=authorized.checked=false;
      compared.disabled=authorized.disabled=outstanding();
      message.textContent=!choice || !selected()?"":outstanding()?"Resolve the outstanding items under Finish this LLC’s returns first.":
        member?(sheetsOnly?"Only this member’s statements are included. Match them to both completed K-1s.":
        "Includes both K-1s, supplements and instructions. "+
        (notice?.partners.find((_,i)=>memberCopy("K1",i)===selected())?.delivery==="attach"?"Deliver the included Schedule K-3 notice with the initial K-1.":
        "Schedule K-3 notice marked received. Keep proof of delivery.")+" Saving does not send these files."):
        "Includes private information for all members. Keep this set with the LLC return.";
      refresh();
    }
    if(!sheetsOnly && data.assembly.prepared.savedCheck==="stored-zip-v1") {
      const check=put(panel,"details","");
      check.id="compareFilled";
      put(check,"summary","Check a saved filled ZIP");
      put(check,"p","To check an earlier download, confirm the two boxes above again, then select the unopened filled ZIP for this destination. The comparison runs on this device and includes instructions and attachments. It cannot check extracted PDFs, direct deposit sets, edits or signatures.");
      input=put(put(check,"label","Saved filled ZIP"),"input","");
      input.type="file";input.accept=".zip";input.autocomplete="off";
      status=put(check,"p","");
      status.setAttribute("aria-live","polite");
      input.onchange=async()=>{
        const file=input.files[0];
        if(!file || input.disabled || !box.contains(panel)) return;
        const request={destination:selected(),compared:compared.checked,authorized:authorized.checked};
        reset();
        const version=revision;
        status.textContent="Checking the saved set…";
        let text;
        try {
          const result=await TaxPdf.comparePrepared(file,data,docs,retain,attachments,request,notice);
          text=result.matches
            ? "Saved set matches this review · "+result.pdfs+" PDF files and START.txt. Check the final pages, signatures and filing method separately."
            : "Saved set differs. Check the case, destination and latest entries. Save a new set before using it.";
        } catch {
          text="Could not compare this file. Check the original ZIP and current review.";
        }
        if(version===revision && box.contains(panel)) status.textContent=text;
      };
    }
    if(choice) choice.onchange=reset;
    compared.onchange=authorized.onchange=refresh;
    reset();
    save.onclick=()=>{
      if(!box.contains(panel) || save.disabled) return;
      const request={destination:selected(),compared:compared.checked,authorized:authorized.checked};
      const filename=data.assembly.year+"-"+selected()+(sheetsOnly?"-statements.zip":"-filled.zip");
      download(filename,()=>sheetsOnly?TaxPdf.supporting(data,docs,attachments,request):
        TaxPdf.prepared(data,docs,retain,attachments,request,notice));
      reset();
    };
  }

  function mount(box,data,docs,retain,attachments,identified,sets,put,download,notice) {
    if(identified) {
      destination(box,data,docs,retain,attachments,put,download,notice);
      if(data.business && docs.B2) PartnerNotice.electionPanel(box,data,docs,put,download);
    }
    else put(box,"strong","Add identity details in step 3 to save both filled returns.");
    put(box,"h3","Blank originals and data files");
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
    if(data.business && identified && attachments.length) destination(box,data,docs,retain,attachments,put,download,notice,true);
  }
  return {mount};
})();
