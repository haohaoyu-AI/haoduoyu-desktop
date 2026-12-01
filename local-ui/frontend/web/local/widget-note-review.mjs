import {beijingDay,LOCAL_SCOPE} from './common.mjs';

const reviewKey=id=>JSON.stringify([LOCAL_SCOPE,'widget-note-review',id]);
export const markWidgetNote=(tx,row)=>tx.put('meta',{
  key:reviewKey(row.id),widgetNoteDate:row.date,widgetNoteId:row.id,
});
export const acknowledgeWidgetNote=(db,id)=>db.transaction(['meta'],'readwrite',tx=>tx.delete('meta',reviewKey(id)));

export async function olderWidgetNotes(db,day=beijingDay(Date.now())){
  return db.transaction(['meta','entities'],'readonly',async tx=>{
    const notes=[];
    for(const marker of await tx.getAll('meta')){
      if(!marker.widgetNoteDate || marker.widgetNoteDate>=day || marker.key!==reviewKey(marker.widgetNoteId))continue;
      const row=await tx.get('entities',JSON.stringify([LOCAL_SCOPE,'note_entry',marker.widgetNoteId]));
      if(row && !row.value.deleted_at)notes.push(row.value);
    }
    return notes;
  });
}
