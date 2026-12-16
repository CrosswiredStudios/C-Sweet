// Private reminders for completed originals. The checklist never edits PDFs,
// reads identity values or submits anything. A payment is not a filing event.
const PaperReview = (() => {
  function details(data,docs,sets,form,method) {
    const postal=data.assembly.postal;
    if(data.business || data.caseTitle!=="personal "+data.assembly.year ||
       postal?.method!=="original-resident-usps-v1" || !["1040","CA540"].includes(form))
      throw Error("Check the household edition and filing instructions.");
    const rule=postal.forms.find(r=>r.form===form);
    const payment=data.payments.find(p=>p.form===form);
    if(!rule || !payment || payment.due!==rule.line || payment.voucher!==rule.voucher ||
        !sets?.federal || !sets?.california || !docs[form])
      throw Error("Missing return or payment instructions.");
    const amount=TaxPayments.balances(data,docs).find(x=>x.rule.form===form)?.due??0;
    const federal=rule.route==="enclosure";
    const enclosed=amount>0 && method===rule.withCheck;
    const card={rule,steps:[],amount};
    if(amount>0 && !enclosed) {
      if(method==="efile") return {...card,stop:"Use the accepted electronic return instructions for payment. Do not mail another return."};
      if(!["paid","online"].includes(method))
        return {...card,stop:"Choose the payment method above first. If you already paid, check that the agency applied it to the correct year."};
      if(rule.route==="balance-and-enclosure")
        return {...card,stop:"Confirm the destination with the FTB before mailing. The return shows an amount due but you are sending no check. The annual instructions group addresses by balance, the directory by payment enclosed. Do not pay twice."};
    } else if(!amount && method) throw Error("Review the updated payment status.");
    const region=federal?sets.federal:sets.california;
    const total=region.reduce((n,r)=>n+r.pages.length,0);
    card.steps.push("Check "+total+" pages in the "+rule.agency+" print review against the completed originals. Recount after changes. Use only the latest set.",
      "Compare "+data.jobs.length+" W-2"+(data.jobs.length===1?"":"s")+" with your records. "+rule.attachments);
    if(!federal) {
      const statements=region.filter(r=>r.spec?.memberFiling);
      if(statements.length) card.steps.push("Confirm each LLC still has not filed. Include "+statements.length+" unfiled LLC statement(s) behind Form 540 before the federal copy. Regenerate after any changes.");
      if(sets.copy) card.steps.push("Include the updated federal return and all supporting schedules behind the California forms.");
      else card.steps.push("No federal copy is indicated for the schedules in the base set. If you add a federal form, including Form 8888 for a split refund, recheck the federal copy requirement.");
      if(data.stateOnlyScheduleA) card.steps.push("Include the state-only Schedule A with California.");
      card.steps.push("If the federal refund uses account instructions, verify the California copy against the final federal version.");
    }
    const sign=data.assembly.prepared[federal?"federal":"california"];
    card.steps.push((data.joint?"Both spouses must sign and date":"Sign and date")+" the completed original by hand on "+rule.title+" "+(federal?"page ":"side ")+sign.signaturePage+".");
    if(enclosed) card.steps.push(federal?
      "Enclose the check or money order and Form 1040-V separately in the same envelope. Leave these loose.":
      "Verify mandatory e-pay and any waiver first. Enclose the check or money order without staples. Omit FTB 3582 on paper.");
    else card.steps.push("Send no check or payment voucher with this return."+(amount?" Verify the electronic payment separately.":""));
    card.address=enclosed?rule.withPayment:rule.withoutPayment;
    card.route=enclosed?"Payment enclosed":"No payment enclosed";
    return card;
  }

  function mount(box,data,docs,sets,identified,payments,put,print) {
    if(data.business) return;
    const postal=data.assembly.postal;
    const title="Paper filing checklist";
    put(box,"h3",title);
    put(box,"p","For completed original individual returns only. The kit contains unfiled review copies. Use the final agency forms. This page does not file or confirm acceptance.");
    if(!identified) {
      put(box,"p","Complete the identity step to check signatures, attachments and mailing options for each return.");
      return;
    }
    put(box,"p","For California residents using standard USPS mail. Verify the current agency address before sending. For other delivery services, amendments, special addresses or notices, use the applicable agency instructions.");
    const cards=put(box,"div","");
    cards.className="print-columns";
    for(const item of postal.forms) {
      const card=put(cards,"div","");
      card.dataset.form=item.form;
      put(card,"strong",item.agency+" · "+item.title);
      const select=put(put(card,"label","Filing plan"),"select","");
      select.autocomplete="off";
      for(const [value,text] of [["","Choose…"],["paper","Original by regular mail"],["other","Already sent or filing electronically"]])
        put(select,"option",text).value=value;
      const output=put(card,"div","");
      output.setAttribute("aria-live","polite");
      for(const [label,href] of [["Current mailing addresses",item.source],["Return instructions",item.instructions]]) {
        const link=put(card,"a",label+" ↗");
        link.target="_blank";link.rel="noreferrer noopener";link.href=href;
      }
      const method=payments.querySelector('[data-form="'+item.form+'"] select');
      function update() {
        output.replaceChildren();
        if(!select.value) return;
        if(select.value!=="paper") {
          put(output,"p","Keep filing acknowledgments or proof of delivery. Check the submission status before taking any further action. Do not mail a duplicate.");
          return;
        }
        const info=details(data,docs,sets,item.form,method?.value??"");
        if(info.stop) {put(output,"p",info.stop).className="brief";return;}
        confirm(output,data,item,info,title,put,print);
      }
      select.onchange=update;
      method?.addEventListener("change",update);
    }
  }
  function confirm(output,data,item,info,title,put,print) {
    const checks=info.steps.map(step=>{
      const label=put(output,"label","");
      const box=put(label,"input","");
      box.type="checkbox";box.autocomplete="off";
      put(label,"span",step);
      return box;
    });
    const status=put(output,"p","");
    const preview=put(output,"div","");
    function refresh() {
      preview.replaceChildren();
      const remaining=checks.filter(c=>!c.checked).length;
      status.textContent=remaining?remaining+" items to check before showing the address.":"Verify this address with the agency before mailing.";
      if(remaining) return;
      const render=parent=>{
        put(parent,"h4",data.assembly.year+" · "+item.title+" · "+info.route);
        for(const line of info.address) put(parent,"div",line);
        put(parent,"p","Use a separate envelope. Keep a copy and proof of mailing. Leave this checklist out of the return.");
      };
      render(preview);
      const save=put(preview,"button","Print private checklist");
      save.type="button";
      save.onclick=()=>print(page=>{
        put(page,"h2",title+" · "+item.agency);
        put(page,"p","For your records only. Confirm the current address. This is not a filing receipt.");
        render(page);
        for(const step of info.steps) put(page,"p",step);
      });
    }
    for(const input of checks) input.onchange=refresh;
    refresh();
  }
  return {details,mount,confirm};
})();
