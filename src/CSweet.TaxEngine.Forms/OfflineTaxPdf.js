// Offline PDF writer for the pinned forms only. All object references and field
// layouts come from the annual compiler. Never parse a user-selected PDF here.
const TaxPdf = (() => {
  function binary(value) {
    const bytes=new Uint8Array(value.length);
    for(let i=0;i<value.length;i++) bytes[i]=value.charCodeAt(i);
    return bytes;
  }
  const hex = text => "<"+Array.from(text,c=>c.charCodeAt(0).toString(16).padStart(2,"0")).join("")+">";
  const num = n => String(Math.round(n*1000)/1000);
  // Helvetica, in thousandths of an em. Include Latin-1 letters in names.
  const widths = [278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,667,667,667,667,667,667,1000,722,667,667,667,667,278,278,278,278,722,722,778,778,778,778,778,584,778,722,722,722,722,667,667,611,556,556,556,556,556,556,889,500,556,556,556,556,278,278,278,278,556,556,556,556,556,556,556,584,611,556,556,556,556,500,556,500];
  const width = text => Array.from(text,c=>widths[c.charCodeAt(0)-32]).reduce((a,b)=>a+b,0)/1000;
  function textValue(value) {
    if(!/[^\x00-\x7f]/.test(value)) return hex(value);
    // PDF text strings use UTF-16BE. The appearance font is WinAnsi.
    return "<feff"+Array.from(value,c=>c.charCodeAt(0).toString(16).padStart(4,"0")).join("")+">";
  }
  function stream(attributes, content) {
    return "<< "+attributes+" /Length "+content.length+" >>\nstream\n"+content+"\nendstream";
  }
  function appearance(widget, ink, font=false) {
    const resources=font ? "/Font << /F0 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >>" : "";
    return stream("/Type /XObject /Subtype /Form /BBox [0 0 "+widget.w+" "+widget.h+
      "] /Resources << "+resources+" >>",ink);
  }
  function tick(widget) {
    // Draw an actual mark, including in readers without Zapf Dingbats.
    return appearance(widget,"q "+widget.w+" 0 0 "+widget.h+" 0 0 cm 0 G 0.13 w 1 J 1 j 0.18 0.51 m 0.42 0.25 l 0.84 0.78 l S Q");
  }
  function lettering(widget, field, value) {
    const {w,h,align}=widget;
    const rows=value.split("\n"), longest=Math.max(...rows.map(width));
    const size=Math.min(widget.size,(h-1)/(rows.length*1.08),field.comb?w/field.limit:(w-2)/longest);
    if(!Number.isFinite(size) || size<5.5) throw Error("The entry would be too small to read.");
    let ink="q BT /F0 "+num(size)+" Tf 0 0 0.38 rg\n";
    function show(x,y,str) {
      ink+="1 0 0 1 "+num(x)+" "+num(y)+" Tm "+hex(str)+" Tj\n";
    }
    rows.forEach((line,i)=>{
      const y=h/2+((rows.length-1)/2-i)*size*1.08-size*0.29;
      if(field.comb) {
        // The 1040 draws two group dividers in each SSN box. Center
        // digits inside the three groups, not across those printed lines.
        if(!field.dividers) {
          const step=w/field.limit;
          [...line].forEach((c,j)=>show((j+.5)*step-width(c)*size/2,y,c));
          return;
        }
        const [a,b]=field.dividers;
        [...line].forEach((c,j)=>{
          const center=j<3 ? (j+.5)*a/3 : j<5 ? a+(j-2.5)*(b-a)/2 : b+(j-4.5)*(w-b)/4;
          show(center-width(c)*size/2,y,c);
        });
      } else {
        const left=w-width(line)*size;
        show(align===2?left-1:align===1?left/2:1,y,line);
      }
    });
    return appearance(widget,ink+"ET Q",true);
  }
  function datasets(packet, values) {
    let pos=0, out="";
    for(const [leaf,[a,b]] of Object.entries(packet.slots).sort((x,y)=>x[1][0]-y[1][0])) {
      if(!values.has(leaf)) continue;
      const escaped=values.get(leaf).replace(/[^\x20-\x7e]|[&<>]/g,c=>"&#"+c.charCodeAt(0)+";");
      out+=packet.raw.slice(pos,a)+"<"+leaf+">"+escaped+"</"+leaf+">";
      pos=b;
    }
    return stream("",out+packet.raw.slice(pos));
  }
  function validateEntry(data,kind,plan,key,name,value) {
    const field=plan.fields[key], binding=data.maps[kind][key];
    if(kind==="CAK1" && data.assembly.memberReceipts.columns.includes(key) &&
        (!data.memberReceipts || value!==data.assembly.memberReceipts.marker))
      throw Error("Check the California supplemental marker.");
    if(!field || !binding || name!==binding[0] || typeof value!=="string" || !value.length ||
       (field.state && value!==binding[1])) throw Error("Unexpected field or selection.");
    if(!field.state && (!/^[\x20-\x7e\u00c0-\u00ff\n]+$/.test(value) ||
       (!field.multiline && value.includes("\n")) || (field.limit && value.length>field.limit)))
      throw Error("Unsupported character, line break or field length.");
    return field;
  }
  const paint=(widget,field,value)=>field.state ? tick(widget) : lettering(widget,field,value);
  function blank(asset,plan) {
    const original=atob(asset.bytes);
    if(original.length!==asset.length || !original.startsWith("%PDF-") ||
        !new RegExp("startxref\\s+"+plan.prev+"\\s+%%EOF\\s*$").test(original.slice(-80))) throw Error("The original PDF is missing or incomplete.");
    return original;
  }
  function fill(data, doc, entries) {
    const kind=template(doc), asset=data.originals[kind], plan=JSON.parse(atob(asset.plan));
    const original=blank(asset,plan);
    const objects=new Map(), values=new Map();
    let size=plan.size;
    function write(id,content) {
      if(objects.has(id)) throw Error("Duplicate PDF object.");
      objects.set(id,content);
      return id+" 0 R";
    }
    for(const {key,name,value} of entries) {
      try {
        const field=validateEntry(data,kind,plan,key,name,value);
        const token=field.state || textValue(value);
        if(field.leaf) {
          if(values.has(field.leaf)) throw Error("Conflicting entries.");
          values.set(field.leaf,value);
        }
        if(field.parent) write(field.id,atob(field.parent)+" /V "+token+" >>");
        for(const widget of field.widgets) {
          let body=atob(widget.prefix);
          if(!field.parent) body+=" /V "+token;
          if(field.state) {
            const on=write(size++,paint(widget,field,value)), off=write(size++,appearance(widget,"q Q"));
            body+=" /AS "+token+" /AP << /N << "+token+" "+on+" /Off "+off+" >> >>";
          } else {
            body+=" /AP << /N "+write(size++,paint(widget,field,value))+" >>";
          }
          write(widget.id,body+" >>");
        }
      } catch(error) {
        throw Error(doc+" · "+key+" · "+error.message+" Check the original and complete this field manually if necessary.");
      }
    }
    if(plan.xfa) write(plan.xfa.id,datasets(plan.xfa,values));
    // Append one incremental section. Previous contents, signatures and
    // references to untouched original pages are preserved byte for byte.
    let changes="\n", index="xref\n0 1\n0000000000 65535 f \n";
    for(const [id,body] of [...objects].sort(([a],[b])=>a-b)) {
      const offset=original.length+changes.length;
      index+=id+" 1\n"+String(offset).padStart(10,"0")+" 00000 n \n";
      changes+=id+" 0 obj\n"+body+"\nendobj\n";
    }
    const start=original.length+changes.length;
    const nonce=crypto.getRandomValues(new Uint8Array(16));
    const trailer="trailer\n<< /Size "+size+" /Root "+plan.root+" 0 R /Info "+plan.info+" 0 R /Prev "+plan.prev+
      " /ID [<"+plan.fileId+"> "+hex(String.fromCharCode(...nonce))+"] >>\nstartxref\n"+start+"\n%%EOF\n";
    return binary(original+changes+index+trailer);
  }

  // Static attachment pages use the same reviewed rows as the print view.
  // Only hex-encoded text enters the PDF stream. All offsets count ASCII bytes.
  const statementFont="<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
  function recipientInk(guide,text,rule,accent,mute,forMember) {
    const compact=guide.sections.length>7;
    let y=633;
    for(const [heading,body] of guide.sections) {
      text(heading,48,y,516,12,accent);
      y-=compact?14:16;
      let line="";
      for(const word of body.split(" ")) {
        const candidate=line?line+" "+word:word;
        if(width(candidate)*10.5<=514) line=candidate;
        else {
          text(line,48,y,516,10.5);
          y-=compact?12:13;
          line=word;
        }
      }
      text(line,48,y,516,10.5);
      y-=compact?18:21;
    }
    if(y<97) throw Error("The K-1 instructions exceed one page. Review this year's layout.");
    text("Full instructions · "+guide.source,48,98,516,10,mute);
    rule(85,0.7,accent);
    text(forMember?"Member instructions. Keep this guide out of the returns.":"Private review copy. Keep this guide out of the returns.",48,64,428,10,mute);
    text("1 of 1",564,64,60,10,mute,true);
  }

  function statementInk(spec,form) {
    const {year,title,subtitle,details,rows,identified}=spec;
    // A combined California K-1 supplement has two identity lines and two
    // three-line explanations. Reserve the entire footer before drawing it.
    const combined=/^CAReceipts-\d{2}$/.test(spec.id) && spec.cents===true &&
      !spec.guide && !spec.notice && details.length===8 && rows.length===4;
    const lastRule=625-details.length*22-18-rows.length*31-10;
    if(!Number.isInteger(year) || year<1900 || year>9999 || (details.length>6 && !combined) || lastRule<=85 ||
        (spec.memberFiling ? !identified || rows.length!==0 || !/^CA540-568-\d{2}$/.test(spec.id) ||
          ![5,6].includes(details.length) || spec.notice || spec.guide || form && form!=="CA540" :
          spec.guide ? rows.length!==0 || details.length!==0 || spec.notice ||
          !/^(CA)?K1Guide-\d{2}$/.test(spec.id) || !spec.guide.sections.length :
          spec.notice ? rows.length!==0 || !/^(K3|B2)Notice-\d{2}$/.test(spec.id) : !rows.length) ||
        rows.length>(spec.id==="CA568-B21" && details.length===3?13:10)) throw Error("Check the attachment layout and year.");
    const navy="0.08 0.16 0.23", accent="0.04 0.32 0.31", mute="0.25 0.31 0.37";
    let ink="";
    function text(value,x,y,max,size,colour=navy,right=false) {
      if(typeof value!=="string" || !/^[\x20-\x7e\u00b7\u00c0-\u00ff]+$/.test(value))
        throw Error("Unsupported character in a statement.");
      const units=width(value.replaceAll("·","."));
      const font=Math.min(size,max/units);
      if(!Number.isFinite(font) || font<8) throw Error("An entry is too long to print on the statement.");
      ink+="BT /F0 "+num(font)+" Tf "+colour+" rg 1 0 0 1 "+num(right?x-units*font:x)+" "+y+" Tm "+hex(value)+" Tj ET\n";
    }
    function rule(y,weight=0.45,colour="0.74 0.78 0.8") {
      ink+=colour+" RG "+weight+" w 48 "+y+" m 564 "+y+" l S\n";
    }
    text("TAX YEAR "+year,48,741,210,10,accent);
    text(spec.memberFiling?"CALIFORNIA   /   INDIVIDUAL":spec.id.startsWith("CA")?"CALIFORNIA   /   LLC":"FEDERAL   /   PARTNERSHIP",564,741,260,10,accent,true);
    rule(728,1.4,accent);
    text(title,48,690,516,22);
    text(subtitle,48,666,516,13,mute);
    if(spec.guide) {
      recipientInk(spec.guide,text,rule,accent,mute,form==="member");
      return ink;
    }
    details.forEach((detail,i)=>text(detail,48,625-i*22,516,11));
    if(spec.memberFiling) {
      rule(85,0.7,accent);
      text(form?"Supporting statement · Form 540 · "+year:"Private review copy · Check filing status before use.",48,64,428,10,mute);
      text("1 of 1",564,64,60,10,mute,true);
      return ink;
    }
    if(spec.notice) {
      rule(85,0.7,accent);
      if(form==="member" && !identified) throw Error("Complete the notice identities first.");
      text(form==="member"?"Partner notice. Keep with your records.":
        identified?"Private review copy. Verify the notice and recipient before use.":
        "Incomplete review copy. Add the partnership and recipient names before use.",48,64,428,10,mute);
      text("1 of 1",564,64,60,10,mute,true);
      return ink;
    }
    const y=625-details.length*22-18;
    ink+=navy+" rg 48 "+(y-10)+" 516 30 re f\n";
    text("Item",60,y,300,11,"1 1 1");
    text("Amount (USD)",552,y,155,11,"1 1 1",true);
    rows.forEach(([label,amount],i)=>{
      if(!Number.isSafeInteger(amount)) throw Error("Recheck whole-dollar statement amounts.");
      const baseline=y-31-i*31;
      text(label,60,baseline,335,11);
      const display=spec.cents?(amount/100).toLocaleString("en-US",{minimumFractionDigits:2,maximumFractionDigits:2}):amount.toLocaleString("en-US");
      text(display,552,baseline,145,11,navy,true);
      rule(baseline-10);
    });
    rule(85,0.7,accent);
    text(form?"Supporting statement · Form "+(form==="1065"?"1065":"568")+" · "+year:
      identified?"Private review copy. Check against the related return before use.":
      "Incomplete review copy. Add identifying details before use.",48,64,428,10,mute);
    text("1 of 1",564,64,60,10,mute,true);
    return ink;
  }
  function statement(spec,form) {
    const ink=statementInk(spec,form);
    const objects=[
      "<< /Type /Catalog /Pages 2 0 R >>",
      "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
      "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F0 4 0 R >> >> /Contents 5 0 R >>",
      statementFont,
      stream("",ink)
    ];
    let body="%PDF-1.4\n", xref="xref\n0 "+(objects.length+1)+"\n0000000000 65535 f \n";
    objects.forEach((object,index)=>{
      xref+=String(body.length).padStart(10,"0")+" 00000 n \n";
      body+=(index+1)+" 0 obj\n"+object+"\nendobj\n";
    });
    return binary(body+xref+"trailer\n<< /Size "+(objects.length+1)+" /Root 1 0 R >>\nstartxref\n"+body.length+"\n%%EOF\n");
  }

  // Store without recompressing the already-compressed agency PDFs. Paths
  // contain form IDs only. No names, identifiers, tax amounts or user paths.
  const crcTable=Uint32Array.from({length:256},(_,v)=>{
    for(let i=0;i<8;i++) v=(v>>>1)^((v&1)?0xedb88320:0);
    return v;
  });
  function archive(data,compose) {
    return zip(append=>compose((doc,bytes)=>{
      if(!/^[A-Za-z0-9-]+$/.test(doc)) throw Error("Unexpected document ID.");
      const path=(doc.startsWith("CA") || doc==="A" && data.stateOnlyScheduleA?"California/":"Federal/")+doc+"-review.pdf";
      append(path,bytes);
    }));
  }
  function zip(compose,recordEntry) {
    const files=[], directory=[];
    let offset=0, length=0;
    const word=v=>[v&255,(v>>>8)&255], long=v=>[...word(v),...word(v>>>16)];
    const ids=new Set();
    function append(path,bytes) {
      if(!/^(?:[A-Za-z0-9-]+\/)?[A-Za-z0-9-]+\.(?:pdf|xfdf|txt)$/.test(path) || ids.has(path.toLowerCase()))
        throw Error("Unexpected or duplicate document ID.");
      ids.add(path.toLowerCase());
      const name=binary(path);
      let crc=0xffffffff;
      for(const byte of bytes) crc=crcTable[(crc^byte)&255]^(crc>>>8);
      const meta=[...word(20),0,0,0,0,0,0,...word(33),...long(~crc),...long(bytes.length),...long(bytes.length),...word(name.length),0,0];
      const local=new Uint8Array([80,75,3,4,...meta,...name]);
      const central=new Uint8Array([80,75,1,2,20,0,...meta,0,0,0,0,0,0,0,0,0,0,...long(offset),...name]);
      recordEntry?.(path,bytes,offset+local.length);
      files.push(local,bytes);
      directory.push(central);
      offset+=local.length+bytes.length;
      length+=central.length;
    }
    compose(append);
    const count=word(directory.length);
    return new Blob([...files,...directory,new Uint8Array([80,75,5,6,0,0,0,0,...count,...count,...long(length),...long(offset),0,0])],
      {type:"application/zip"});
  }
  function requiredValue(docs,form,key) {
    const entries=docs[form].filter(e=>e.key===key);
    if(entries.length!==1 || !entries[0].value?.trim()) throw Error("Check "+form+" and the "+key+" entry.");
    return entries[0].value;
  }

  // Statements and prepared returns share the same authorization, roster,
  // outstanding item and regeneration checks. Never trust a supplied sheet.
  function verifyBusiness(data,docs,attachments,request,both) {
    const plan=data.assembly.supportingSheets;
    if(!data.business || plan?.method!=="identified-llc-statements-v1" || data.assembly.year!==data.partnershipReview.year ||
       request?.compared!==true || request?.authorized!==true)
      throw Error("Confirm the statement contents and destination before downloading.");
    const {destination}=request, member=data.members.findIndex((_,i)=>memberCopy("K1",i)===destination);
    if(!plan.returns.includes(destination) && member<0 && !(both && destination==="LLC"))
      throw Error("Choose a return or individual recipient.");
    const pending=PartnershipFiling.openItems(data,docs,true);
    if(Object.entries(pending).some(([id,items])=>(both || member>=0 || id===destination) && items.length))
      throw Error("Complete outstanding items under Finish this LLC’s returns before saving these statements.");
    const read=(form,key)=>requiredValue(docs,form,key);
    const company={name:read("1065","name"),ein:read("1065","ein").replace("-",""),
      activity:read("1065","activity"),product:read("1065","product"),sos:read("CA568","sos")};
    if(read("CA568","ein")!==displayEin(company.ein) || read("CA568","name")!==company.name ||
       !/^\d{12}$/.test(company.sos)) throw Error("Check both LLC identities.");
    const seen=new Set();
    const people=data.members.map((_,i)=>{
      const us=memberCopy("K1",i), ca=memberCopy("CAK1",i);
      const name=read(ca,"member"),ssn=read(ca,"ssn");
      validateSSN(ssn,seen);
      if(read(us,"ssn")!==ssn || read(us,"member").split("\n")[0]!==name ||
         read(us,"company").split("\n")[0]!==company.name || read(ca,"name")!==company.name ||
         read(us,"ein")!==displayEin(company.ein) || read(ca,"ein")!==company.ein || read(ca,"sos")!==company.sos)
        throw Error("Check the member and LLC identities on both K-1s.");
      return {name,ssn};
    });
    // Regenerate all statement contents from the identities in these forms.
    // This also binds the summary and each Statement A to the current trade.
    const expected=attachmentPages(data,{company,members:people});
    if(JSON.stringify(expected)!==JSON.stringify(attachments))
      throw Error("Regenerate all supporting statements from the current entries.");
    return {member,people,destination};
  }

  function supporting(data,docs,attachments,request) {
    const {member,people,destination}=verifyBusiness(data,docs,attachments,request,false);
    const sets=printSets(data,docs,{},attachments);
    return zip(append=>{
      let count=0;
      for(const [form,folder,group] of [["1065","Federal",sets.federal],["CA568","California",sets.california]]) {
        if(member<0 && form!==destination) continue;
        for(const {doc,spec} of group) {
          if(!spec || member>=0 && spec.memberIndex!==member) continue;
          if(!spec.identified || spec.guide || spec.notice || spec.year!==data.assembly.year ||
              (member>=0 && spec.memberId!==people[member].ssn)) throw Error("Check the supporting statement recipient.");
          append(folder+"/"+doc+".pdf",statement(spec,form));
          count++;
        }
      }
      if(!count) throw Error("No supporting statements for this selection.");
    });
  }

  // Fill the agency fields directly, with the original file as the first
  // revision. Never use reconstructed print pages for these packages.
  function prepared(data,docs,retain,attachments,request,notice,recordEntry) {
    const {assembly,business}=data, policy=assembly.prepared;
    if(policy?.method!=="filled-agency-v1" || request?.compared!==true || request?.authorized!==true)
      throw Error("Check the edition, entries and destination before saving.");
    const privateRefund=!business && request.destination==="private-refund";
    let member=-1, usBank=false;
    if(business) {
      ({member}=verifyBusiness(data,docs,attachments,request,true));
      if(member<0 && request.destination!=="LLC") throw Error("Select the LLC or one member.");
      verifyNonfarmEarnings(data);
    } else {
      if(!privateRefund && request.destination!=="personal") throw Error("Choose the household return.");
      const policy=assembly.deposit;
      const hasBank=rule=>docs[rule.main].some(row=>/^(?:route|account|checking|savings|deposit)\d+$/.test(row.key) || row.key==="split");
      usBank=hasBank(policy.federal) || !!docs[policy.federal.split];
      if((usBank || hasBank(policy.california))!==privateRefund ||
         (privateRefund && policy.editable!=="private-originals-v1"))
        throw Error("Use the separate private deposit download for bank entries.");
      const keys=["ssn",...(data.joint?["spouseSsn"]:[]),...Array.from({length:data.kids},(_,i)=>"ssn"+i)];
      const used=new Set();
      for(const key of keys) {
        const id=requiredValue(docs,"1040",key);
        validateSSN(id,used);
        if(requiredValue(docs,"CA540",key)!==dashed(id)) throw Error("Check household IDs on both returns.");
      }
    }
    const sets=printSets(data,docs,retain,attachments);
    const copyFolder=policy.federalCopyFolder;
    if(sets.copy && (business || !copyFolder)) throw Error("Check this year's federal copy instructions.");
    if(privateRefund && sets.copy && usBank && request.copyConfirmed!==true)
      throw Error("Confirm the federal account instructions in the California copy.");
    const notes=[assembly.year+" · "+(member>=0?"One member’s K-1 set":business?"LLC returns · all members":"Individual returns"),
      "Private and unencrypted. No signature, payment, filing or delivery has taken place.",
      "Check every field, selection and page in a desktop PDF viewer and in print preview.",
      "Keep unused pages and this list out of the returns. Only use the latest corrected copies."];
    const enclosures=member<0?[]:PartnerNotice.enclosures(data,docs,notice,member);
    if(member>=0) {
      notes.push("Match both K-1s and statements to the final LLC forms before issue.",
        "Give the member both sets of instructions. Keep proof of delivery.",
        enclosures.some(p=>p.notice)?"Deliver the enclosed Schedule K-3 notice with the initial K-1.":
          "Schedule K-3 notice previously received. Keep the delivery record.");
      if(docs.B2) notes.push("Handle the separate election notice after the timely election is made.");
    }
    else notes.push("Complete missing items on the originals. Follow the agency instructions and steps 4 and 5.",
      "Use the chosen filing channel’s signature process. Paper signature pages below apply only if eligible.",
      privateRefund?"Contains bank details in editable PDFs. Keep these files private and verify every digit. No PINs or payment vouchers. Never submit this ZIP.":
        "Bank details, PINs, payment vouchers and separate notices are excluded. Never submit this ZIP.");
    if(!business && data.owners.length) {
      notes.push("Reconfirm each partnership’s filing status and both K-1s before signing. Regenerate after changes.");
      if(sets.california.some(item=>item.spec?.memberFiling))
        notes.push("Attach each unfiled LLC statement to Form 540 before the federal copy. Remove it if the LLC has since filed and regenerate the return.");
    }
    if(!business) notes.push("Attach the correct W-2 copies to the two originals. Complete any applicable IP PINs by hand.");
    return zip(append=>{
      const copies=[];
      for(const [scope,folder,items] of [["federal","Federal",sets.federal],
          ["california","California",sets.california.slice(0,sets.stateCount)]]) {
        const us=scope==="federal", {form,signaturePage}=policy[scope];
        if(form!==items[0].doc || !items[0].pages.includes(signaturePage)) throw Error("Check the main form and signature page.");
        const k1=member>=0?memberCopy(us?"K1":"CAK1",member):null;
        const selected=k1?items.filter(row=>row.spec?row.spec.memberIndex===member:row.doc===k1):items;
        if(k1 && selected[0]?.doc!==k1) throw Error("Missing recipient form.");
        notes.push("",folder);
        for(const [i,{doc,entries,pages,spec}] of selected.entries()) {
          const name=String(i+1).padStart(3,"0")+"-"+doc+".pdf";
          if(spec && (!spec.identified || spec.guide || spec.notice || k1 && spec.memberId!==requiredValue(docs,k1,"ssn")))
            throw Error("Check the statement identities.");
          const bytes=spec?statement(spec,form):fill(data,doc,entries);
          append(folder+"/"+name,bytes);
          if(us && sets.copy) copies.push([name,bytes]);
          notes.push(name+" · PDF pages "+pages.join(", "));
        }
        if(k1) {
          notes.push(assembly.memberInstructions[scope].source);
          continue;
        }
        const signer=business?(us?"Partner or LLC member":"Authorized member or manager"):data.joint?"Both spouses":"Taxpayer";
        notes.push(signer+" · sign and date "+form+" on PDF page "+signaturePage+" if filing on paper.",
          assembly.originals[us?"US":"CA"]);
        if(!business) {
          notes.push(assembly.postal.forms.find(rule=>rule.form===form).attachments);
          if(!us && sets.copy) notes.push("Federal copy required. Put "+copyFolder+" behind California using the Federal page list above.",
            "This copy reflects the federal files as downloaded. If anything changes, replace it with a copy of the final federal return, including all schedules.");
        } else if(us) {
          if(data.centerChoice==="paper") notes.push(PartnershipPaper.check(data).note,assembly.partnershipFiling.count.regulation,
            PartnershipPaper.printNotice(assembly.partnershipFiling),assembly.filingCenter.instructions);
          notes.push("Recheck electronic filing requirements and item C on each K-1 before choosing a route.",
            assembly.partnershipFiling.instructions);
        } else notes.push("Use an authorized electronic filing channel unless an applicable waiver is confirmed.",
          assembly.partnershipFiling.waiver,"Keep federal K-1s separate. Check any additional required attachments.");
      }
      // Reuse the actual bytes so even the incremental revision IDs agree.
      for(const [name,bytes] of copies) append(copyFolder+"/"+name,bytes);
      if(enclosures.length) {
        notes.push("","Member only");
        for(const page of enclosures) {
          const path="Member/"+page.id+".pdf";
          append(path,statement(page,"member"));
          notes.push(path+" · PDF pages 1");
        }
      }
      append("START.txt",new TextEncoder().encode(notes.join("\r\n")+"\r\n"));
    },recordEntry);
  }

  // Recreate a consented export using only trusted offsets from our own writer.
  // Never parse, decompress, render or follow anything from the selected file.
  async function comparePrepared(file,data,docs,retain,attachments,request,notice) {
    if(data.assembly.prepared.savedCheck!=="stored-zip-v1" || request?.destination==="private-refund")
      throw Error("Select a standard filled set from this guide.");
    const entries=[];
    const expected=prepared(data,docs,retain,attachments,request,notice,
      (path,bytes,start)=>entries.push({path,bytes,start}));
    if(!file || file.size!==expected.size) return {matches:false};
    const actual=new Uint8Array(await file.arrayBuffer());
    if(actual.length!==expected.size) return {matches:false};
    const restored=new Set();
    for(const {bytes,start} of entries) {
      // Only the second ID in the incremental trailer is random. Restore
      // it once per original. Federal-Copy reuses the very same byte array.
      if(restored.has(bytes)) continue;
      restored.add(bytes);
      const tail=String.fromCharCode(...bytes.subarray(-192));
      const id=/\/ID \[<[0-9a-fA-F]+> <([0-9a-f]{32})>\] >>\nstartxref\n\d+\n%%EOF\n$/.exec(tail);
      if(!id) continue;
      const offset=bytes.length-tail.length+id.index+id[0].indexOf("> <")+3;
      const saved=actual.subarray(start+offset,start+offset+32);
      if(!/^[0-9a-f]{32}$/.test(String.fromCharCode(...saved))) return {matches:false};
      bytes.set(saved,offset);
    }
    // Compare every byte, including the directory, CRCs, instructions and
    // repeated federal copies. Nothing from the selection is exported.
    const replay=zip(add=>entries.forEach(({path,bytes})=>add(path,bytes)));
    const canonical=new Uint8Array(await replay.arrayBuffer());
    if(!canonical.every((v,i)=>v===actual[i])) return {matches:false};
    return {matches:true,pdfs:entries.filter(({path})=>path.endsWith(".pdf")).length};
  }

  // Reuse the checked page selection, but never modify the agency PDFs.
  // One folder per instance keeps each XFDF reference local and unambiguous.
  function originals(data,docs,retain,attachments,region,identified) {
    const policy=data.assembly.originals;
    if(policy?.method!=="paired-xfdf-v1" || !["US","CA"].includes(region) || !policy[region])
      throw Error("Check the original form instructions.");
    const sets=printSets(data,docs,retain,attachments);
    const state=region==="CA", group=state?sets.california:sets.federal;
    const utf8=new TextEncoder(), encode=text=>utf8.encode(text);
    const lines=[data.assembly.year+" · "+(state?"California":"Federal")+" · "+group[0].doc+" · Private working files",
      "Extract this ZIP into a new private folder for this taxpayer or LLC. It is unencrypted.",
      identified?"Includes private details. Check all identities.":"Identity omitted. Enter all required details on the forms.",
      "For each folder, open the blank PDF. Import the matching XFDF with a compatible desktop editor",
      "or use the entries in step 4 to fill it manually. Save a new copy. Reopen and check every field,",
      "selection, continuation page and attachment in print preview. Page numbers refer to the blank PDF.",
      "If supported, export XFDF from the saved copy to compare in step 4. Never submit the data files.",
      "Only the pages listed below were selected for review. Keep unused pages and instructions separately.",""];
    return zip(append=>{
      for(const [index,item] of group.entries()) {
        const {doc,kind,pages,entries,plan,spec}=item;
        if(!/^[A-Za-z0-9-]+$/.test(doc)) throw Error("Unexpected original form name.");
        const folder=String(index+1).padStart(3,"0")+"-"+doc;
        if(state && index===sets.stateCount)
          lines.push("","Federal copy required. Use a copy of the completed federal return including later changes.",
            "The following pairs are for reference only. Do not complete the federal return twice.");
        if(spec) {
          if(spec.memberFiling) {
            lines.push(folder+" · Confirm the LLC still has not filed. Include the current statement with Form 540.");
            append(folder+"/"+doc+".pdf",statement(spec,"CA540"));
            continue;
          }
          lines.push(folder+" · Supporting statement for review. Use Prepare supporting statements in the guide or complete separately.");
          append(folder+"/"+doc+"-review.pdf",statement(spec));
          continue;
        }
        const used=new Set();
        for(const {key,name,value} of entries) {
          validateEntry(data,kind,plan,key,name,value);
          if(used.has(name)) throw Error("Duplicate form field.");
          used.add(name);
        }
        lines.push(folder+" · PDF pages "+pages.join(", ")+" · "+entries.length+" fields");
        append(folder+"/"+doc+".pdf",binary(blank(data.originals[kind],plan)));
        append(folder+"/"+doc+".xfdf",encode(xfdf(doc,entries)));
      }
      lines.push("","Before filing",policy[region],
        "Return to steps 4 and 5 to check missing items, signatures, filing method, deadlines and payments.",
        "Keep checklists and payment vouchers separate. Bank details and signing PINs are not included.",
        "This ZIP does not file, authorize, pay or establish filing eligibility.");
      if(data.business) {
        const open=PartnershipFiling.openItems(data,docs,identified)[group[0].doc];
        if(open.length) lines.push("","Complete separately",...open,"");
      }
      if(data.business) lines.push("Keep all-member files private. Do not issue review copies to members.",
        state?"Check additional federal attachments separately. Keep federal K-1s out of the California set.":
        "Match every K-1 to its member and supplements. Verify box 20 codes and statement markers.");
      else lines.push("Reconcile W-2s and withholding statements and attach the required copies separately.");
      append("START.txt",encode(lines.join("\r\n")+"\r\n"));
    });
  }
  function bundle(data, docs, attachments=[]) {
    CashMethod.verify(data);
    verifyDeductions(data,docs,attachments);
    MemberReceipts.verify(data,docs,attachments);
    BusinessActivity.verify(data,docs,attachments);
    return archive(data,append=>{
      for(const [doc,entries] of Object.entries(docs)) append(doc,fill(data,doc,entries));
      for(const page of attachments) append(page.id,statement(page));
      for(const page of MemberFiling.pages(data,docs)) append(page.id,statement(page));
    });
  }
  function privateBundle(data,sets) {
    return archive(data,append=>{
      append("Federal-private",printCopy(data,sets.federal));
      append("CA-private",printCopy(data,sets.california));
    });
  }
  // Compile the selected return from reviewed page art and the exact same
  // appearance streams as the editable originals. No form names can collide,
  // and the output does not retain scripts, XFA, annotations or unused forms.
  function printSets(data, docs, retain={}, attachments=[]) {
    const rules=data.assembly, business=data.business;
    // An identity-only schedule (e.g. EIC) has no entries in a private
    // preview until the taxpayer chooses to include identifying details.
    if(!rules || !Object.entries(data.lines).every(([k,lines])=>Object.hasOwn(docs,k) &&
        Array.isArray(docs[k]) && (docs[k].length || !Object.keys(lines).length)))
      throw Error("Check the forms and assembly edition.");
    const statements=new Map(attachments.map(s=>[s.id,s]));
    if(statements.size!==attachments.length || attachments.some(s=>s.year!==rules.year))
      throw Error("Check statement IDs and years.");
    if(business) {
      const title="business "+rules.year;
      if((data.caseTitle!==title && !data.caseTitle.startsWith(title+" ")) ||
          !docs["1065"] || !docs.CA568 || !rules.federalStatements || !rules.stateStatements)
        throw Error("Check the partnership forms and assembly edition.");
      verifyDeductions(data,docs,attachments);
      MemberReceipts.verify(data,docs,attachments);
      BusinessActivity.verify(data,docs,attachments);
      checkBusinessSet(data,docs,statements);
    } else if(data.caseTitle!=="personal "+rules.year || !docs["1040"] || !docs.CA540 ||
        Object.keys(docs).length!==Object.keys(data.lines).length || statements.size)
      throw Error("Check the personal forms and assembly edition.");
    const eligible=optionalLossForms(data);
    for(const [key,skip] of Object.entries(retain))
      if(!eligible.includes(key) || typeof skip!=="boolean") throw Error("Check the loss form filing exception.");
    const plans=new Map(), seen=new Set(), renamed=rules.stateOnlyItemization;
    function collect(rows,additional=[]) {
      const group=[];
      function appendStatement(doc) {
        const spec=statements.get(doc);
        if(!spec) return;
        group.push({doc,pages:[1],spec});
        statements.delete(doc);
      }
      for(const rule of rows) {
        const kind=rule.kind;
        const copies=rule.perMember ? data.members.map((_,i)=>memberCopy(kind,i)) :
          rule.instances?.map(i=>kind+"-"+i) || [kind];
        for(const [i,doc] of copies.entries()) {
          if(!Object.hasOwn(docs,doc)) continue;
          if(seen.has(doc)) throw Error("Duplicate attachment.");
          seen.add(doc);
          if(retain[doc]) continue;
          if(!plans.has(kind)) plans.set(kind,JSON.parse(atob(data.originals[kind].plan)));
          const plan=plans.get(kind), art=plan.print;
          if(!art || art.pages.length!==rule.pages) throw Error("Check the print layout for "+doc+".");
          const entries=docs[doc], used=new Set();
          for(const item of entries) {
            const field=plan.fields[item.key];
            if(!field) throw Error("Unknown field on "+doc+".");
            for(const w of field.widgets) used.add(w.position[0]);
          }
          const pages=[];
          art.pages.forEach((page,i)=>{
            if((page===null)!==Boolean(rule.keep?.includes(i+1))) throw Error("Check retained pages for "+doc+".");
            if(page && (!rule.populatedOnly || used.has(i+1))) pages.push(i+1);
          });
          if(!pages.length) throw Error("Missing return pages on "+doc+".");
          group.push({doc,kind,pages,entries,plan});
          if(rule.memberStatement) appendStatement(memberCopy(rule.memberStatement,i));
          if(kind==="K1") {
            appendStatement(memberCopy(rules.businessActivity.member,i));
            appendStatement(memberCopy(rules.obligations.member,i));
          }
        }
      }
      additional.forEach(appendStatement);
      return group;
    }
    const federal=collect(rules.federal,rules.federalStatements), state=collect(rules.state,rules.stateStatements);
    if(seen.size!==Object.keys(docs).length || statements.size) throw Error("An attachment has no reviewed print order.");
    if(business) return {federal,california:state,copy:false,stateCount:state.length};
    if(data.stateOnlyScheduleA) {
      const index=federal.findIndex(f=>f.kind===renamed);
      if(index<0 || !docs.CAAdj) throw Error("Check state itemization.");
      state.push(...federal.splice(index,1));
    }
    for(const spec of MemberFiling.pages(data,docs)) state.push({doc:spec.id,pages:[1],spec});
    const copy=federal.slice(1).some(f=>!rules.federalCopyExceptions.includes(f.kind));
    return {federal,california:copy?state.concat(federal):state,copy,stateCount:state.length};
  }

  // Entity statements must match their return, including identity and every
  // category. Neither belongs in a member archive or on the other return.
  function verifyDeductions(data,docs,attachments) {
    if(!data.business || !Object.keys(docs).length) return;
    for(const [form,key,id] of [["1065","21","1065-21"],["CA568","B21","CA568-B21"]]) {
      const matches=attachments.filter(item=>item.id===id);
      if(!docs[form]) {
        if(matches.length) throw Error("Unexpected entity expense statement.");
        continue;
      }
      const entry=k=>docs[form].find(row=>row.key===k)?.value;
      const amount=data.lines[form][key];
      if(matches.length!==(amount>0?1:0) || (amount!==undefined && entry(key)!==String(amount)))
        throw Error("Check the deduction statement and total on "+form+".");
      if(!matches.length) continue;
      const company=entry("ein")?{ein:entry("ein").replace("-",""),name:entry("name"),sos:entry("sos")}:null;
      if(JSON.stringify(matches[0])!==JSON.stringify(deductionsPage(data,company,form==="CA568")))
        throw Error("Recheck expense categories and identity against "+form+".");
    }
  }

  function checkBusinessSet(data,docs,statements) {
    CashMethod.verify(data);
    const count=data.members.length, hasQbi=data.statements.length>0;
    const entry=(doc,key)=>docs[doc]?.find(e=>e.key===key)?.value;
    if(count<2 || data.lines["1065"].members!==count || data.lines.CA568.members!==count ||
        !!entry("1065","hasOwners")!==!!docs.B1 || !!entry("1065","scheduleB33Yes")!==!!docs.B2 ||
        (docs.B2 && entry("B2","total3")!==String(count)))
      throw Error("Check Schedule B and the member count.");
    if(statements.has("ScheduleK-20c")!==hasQbi)
      throw Error("Check the entity statements.");
    for(const i of data.members.keys()) {
      const fed=memberCopy("K1",i), ca=memberCopy("CAK1",i), page=statements.get(memberCopy("StatementA",i));
      checkCenter(data,docs[fed]);
      const amount=String(data.lines[fed]["1"]), id=entry(fed,"ssn");
      if(entry(fed,"1")!==amount || entry(ca,"1b")!==amount || id!==entry(ca,"ssn") ||
          hasQbi!==!!page ||
          (page && (page.memberIndex!==i || page.memberId!==id)))
        throw Error("Check each member’s K-1 and statement before printing.");
    }
  }

  function optionalLossForms(data) {
    const pal=data.lines["8582"];
    if(!pal || !data.properties.length || data.annualShares.length || data.differingPrior || data.differingBasis || Object.hasOwn(pal,"VTa") ||
        !(pal["1d"]<0 && pal["9"]===-pal["1d"])) return [];
    // Rental-only loss fully covered by the allowance. The federal
    // exception also requires no carry-in and MAGI before the phaseout.
    const choices=["CA3801"];
    if(pal["1c"]===0 && pal["6"]<=data.rentalAllowanceStart) choices.push("8582");
    return choices;
  }

  // Keep private entries local. Freeze the printed glyphs at 576 dpi so a
  // second computer or PDF reader cannot replace the selected typeface.
  function fixedEntry(family,points,widget,field,value,doc,key) {
    if(field.state) return tick(widget);
    const scale=8, canvas=document.createElement("canvas");
    const w=canvas.width=Math.floor(widget.w*scale), h=canvas.height=Math.floor(widget.h*scale);
    const ctx=canvas.getContext("2d"), rows=value.split("\n");
    const fail=()=>{throw Error(doc+" field "+key+" cannot print at the required size. Check the entry or use the original form.");};
    if(!ctx || field.comb || !w || !h) fail();
    const type=points*scale+'px "'+family+'", ';
    for(const [i,line] of rows.entries()) {
      ctx.font=type+"monospace";
      const a=ctx.measureText(line);
      ctx.font=type+"serif";
      const b=ctx.measureText(line);
      const gap=w-a.width, x=widget.align===2?gap-scale:widget.align===1?gap/2:scale;
      const y=h/2+((i-(rows.length-1)/2)*1.08+.29)*points*scale;
      if(a.width!==b.width || gap<scale || x-a.actualBoundingBoxLeft<1 ||
         x+a.actualBoundingBoxRight>w-1 || y-a.actualBoundingBoxAscent<1 ||
         y+a.actualBoundingBoxDescent>h-1) fail();
      ctx.fillText(line,x,y);
    }
    // One opaque bit per printed dot, padded to a byte boundary per row.
    // Transparent background preserves the lines on the official page.
    const pixels=ctx.getImageData(0,0,w,h).data, stride=Math.ceil(w/8);
    const mask=new Uint8Array(stride*h);
    for(let y=0;y<h;y++) for(let x=0;x<w;x++)
      if(pixels[4*(y*w+x)+3]>=128) mask[y*stride+(x>>3)]|=128>>(x&7);
    if(!mask.some(Boolean)) fail();
    const bits=Array.from(mask,v=>v.toString(16).padStart(2,"0")).join("");
    return appearance(widget,"q 0 g "+num(w/scale)+" 0 0 "+num(h/scale)+" 0 0 cm\n"+
      "BI /W "+w+" /H "+h+" /IM true /BPC 1 /D [1 0] /F /AHx ID\n"+bits+">\nEI Q");
  }

  async function paperK1(data,docs,attachments,request) {
    const {paperEntry:rule}=data.assembly.partnershipFiling;
    if(request?.destination!=="1065" || data.centerChoice!=="paper" ||
       request.plan!==PartnershipPaper.check(data).plan)
      throw Error("Recheck the Form 1065 paper filing plan.");
    verifyBusiness(data,docs,attachments,request,false);
    verifyNonfarmEarnings(data);
    const group=printSets(data,docs,{},attachments).federal.filter(item=>item.kind==="K1");
    if(group.length!==data.members.length || group.some((row,i)=>row.doc!==memberCopy("K1",i) ||
        row.pages.length!==1 || row.pages[0]!==1))
      throw Error("Recheck the federal K-1 roster.");
    if(rule?.method!=="local-k1-v1" || rule.postscript!=="HelveticaLTStd-Light" || rule.points!==10)
      throw Error("Check this edition’s K-1 typography.");
    const family="K1"+crypto.getRandomValues(new Uint32Array(2)).join("");
    let face;
    try {
      face=new FontFace(family,'local("'+rule.postscript+'")');
      await face.load();
      if(face.status!=="loaded") throw Error();
      document.fonts.add(face);
    } catch {
      throw Error("Helvetica Light Standard is unavailable or browser access is blocked. No print PDF was created. Use the blank IRS form or prepare the K-1s separately.");
    }
    try {
      return printCopy(data,group,fixedEntry.bind(null,family,rule.points));
    } finally {document.fonts.delete(face);}
  }

  function blankK1(data) {
    const asset=data.originals.K1;
    return binary(blank(asset,JSON.parse(atob(asset.plan))));
  }

  function printCopy(data, group, entryPaint=paint) {
    if(!group.length || !group[0].plan) throw Error("Missing main return.");
    const resources=new Map(), objects=new Map();
    const ref=id=>id+" 0 R";
    function write(id,body) {
      if(!Number.isSafeInteger(id) || id<1 || objects.has(id)) throw Error("Duplicate print resource.");
      objects.set(id,body);
      return ref(id);
    }
    for(const {kind,plan} of group) {
      if(!plan || resources.has(kind)) continue;
      const art=plan.print;
      art.objects.forEach((body,i)=>write(art.first+i,atob(body)));
      resources.set(kind,art);
    }
    let next=Math.max(...objects.keys())+1;
    const kids=[];
    let font;
    for(const {doc,kind,pages,entries,plan,spec} of group) {
      if(spec) {
        font ??= write(next++,statementFont);
        const ink=write(next++,stream("",statementInk(spec)));
        kids.push(write(next++,"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "+
          "/Resources << /Font << /F0 "+font+" >> >> /Contents "+ink+" >>"));
        continue;
      }
      const placements=pages.map(()=>[]);
      const registered=new Set();
      for(const {key,name,value} of entries) {
        const field=validateEntry(data,kind,plan,key,name,value);
        for(const widget of field.widgets) {
          if(registered.has(widget.id)) throw Error("Duplicate print field on "+doc+".");
          registered.add(widget.id);
          const [number,x,y]=widget.position;
          const index=pages.indexOf(number);
          if(index<0) {
            if(plan.print.pages[number-1]!==null) throw Error("Missing page for "+doc+".");
            continue; // A worksheet retained in the editable originals.
          }
          placements[index].push({x,y,appearance:write(next++,entryPaint(widget,field,value,doc,key))});
        }
      }
      pages.forEach((number,index)=>{
        const [art,w,h]=plan.print.pages[number-1];
        if(!objects.has(art)) throw Error("Missing page artwork on "+doc+".");
        let names="/Base "+ref(art), content="q /Base Do Q\n";
        placements[index].forEach(({x,y,appearance},i)=>{
          names+=" /Entry"+i+" "+appearance;
          content+="q 1 0 0 1 "+num(x)+" "+num(y)+" cm /Entry"+i+" Do Q\n";
        });
        const ink=write(next++,stream("",content));
        kids.push(write(next++,"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+w+" "+h+
          "] /Resources << /XObject << "+names+" >> >> /Contents "+ink+" >>"));
      });
    }
    write(1,"<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /PrintScaling /None >> >>");
    write(2,"<< /Type /Pages /Count "+kids.length+" /Kids ["+kids.join(" ")+"] >>");
    // The compiled artwork ID ranges can have gaps. Emit only in-use
    // subsections, preserving the original references within each template.
    let body="%PDF-1.7\n%\xE2\xE3\xCF\xD3\n", xref="xref\n0 1\n0000000000 65535 f \n";
    for(const id of [...objects.keys()].sort((a,b)=>a-b)) {
      xref+=id+" 1\n"+String(body.length).padStart(10,"0")+" 00000 n \n";
      body+=id+" 0 obj\n"+objects.get(id)+"\nendobj\n";
    }
    return binary(body+xref+"trailer\n<< /Size "+next+" /Root 1 0 R >>\nstartxref\n"+body.length+"\n%%EOF\n");
  }
  const noticePdf=spec=>new Blob([statement(spec)],{type:"application/pdf"});
  function electionNotice(data,docs,i,request) {
    const page=PartnerNotice.election(data,docs,i,request);
    return new Blob([statement(page,"member")],{type:"application/pdf"});
  }
  return {fill,zip,statement,bundle,originals,prepared,comparePrepared,electionNotice,supporting,privateBundle,printSets,printCopy,paperK1,blankK1,optionalLossForms,noticePdf};
})();
