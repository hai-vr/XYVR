import './TagEditor.css';
import {useState} from "react";
import {ArrowDown, ArrowUp, Trash2, X} from "lucide-react";
import {useTranslation} from "react-i18next";
import {DotNetApi} from "../DotNetApi.ts";
import type {FrontIndividual, FrontTag, FrontTagResult} from "../types/CoreTypes.ts";
import {type DebugFlags, DemonstrationMode} from "../types/DebugFlags.ts";
import {useTags} from "./Tags.tsx";

// The color picker needs a value even when the tag has no color.
const NO_COLOR_PLACEHOLDER = '#808080';

interface TagEditorProps {
    individual: FrontIndividual;
    debugMode: DebugFlags;
}

function TagEditor({individual, debugMode}: TagEditorProps) {
    const dotNetApi = new DotNetApi();
    const {t} = useTranslation();
    const {tags} = useTags();
    const [newName, setNewName] = useState('');
    const [problem, setProblem] = useState('');
    const [deletingGuid, setDeletingGuid] = useState<string | undefined>(undefined);

    const assigned = (individual.tags ?? [])
        .map(guid => tags.find(tag => tag.guid === guid))
        .filter(tag => tag !== undefined);
    const assignedGuids = assigned.map(tag => tag.guid);
    const others = tags.filter(tag => !assignedGuids.includes(tag.guid));
    // Names of tags can say as much about people as their names do.
    const censored = debugMode.demoMode !== DemonstrationMode.Disabled;

    const assign = async (guids: string[]) => {
        setProblem('');
        await dotNetApi.appApiSetIndividualTags(individual.guid, JSON.stringify(guids));
    };

    const report = (json: string) => {
        const result: FrontTagResult = JSON.parse(json);
        setProblem(result.problem === 'None' ? '' : t(`tags.problem.${result.problem}`));
        return result;
    };

    const update = async (tag: FrontTag, name: string, color: string) =>
        report(await dotNetApi.appApiUpdateTag(tag.guid, name, color));

    const move = async (index: number, by: number) => {
        const guids = [...assignedGuids];
        [guids[index], guids[index + by]] = [guids[index + by], guids[index]];
        await assign(guids);
    };

    const create = async () => {
        if (!newName.trim()) return;
        const result = report(await dotNetApi.appApiCreateTag(newName, ''));
        if (result.tag) {
            setNewName('');
            await assign([...assignedGuids, result.tag.guid]);
        }
    };

    return (
        <div className="tag-editor">
            <h4>{t('tags.title')}</h4>

            {assigned.map((tag, index) => (
                <div key={tag.guid} className="tag-row">
                    <input type="color" value={tag.color ?? NO_COLOR_PLACEHOLDER} title={t('tags.color.title')}
                           className={tag.color ? '' : 'tag-no-color'}
                           onChange={e => update(tag, tag.name, e.target.value)}/>
                    {/* Recreated when the name changes, so that it shows the saved name. */}
                    <input key={tag.name} type={censored ? 'password' : 'text'} defaultValue={tag.name} className="tag-name"
                           title={t('tags.name.title')} style={{color: tag.color ?? undefined}}
                           onBlur={async e => {
                               const input = e.target;
                               if (input.value === tag.name) return;
                               const result = await update(tag, input.value, tag.color ?? '');
                               if (result.problem !== 'None') input.value = tag.name;
                           }}
                           onKeyDown={e => e.key === 'Enter' && e.currentTarget.blur()}/>
                    <button className="icon-button" disabled={!tag.color} title={t('tags.removeColor.title')}
                            onClick={() => update(tag, tag.name, '')}><X size={16}/></button>
                    <button className="icon-button" disabled={index === 0} title={t('tags.moveUp.title')}
                            onClick={() => move(index, -1)}><ArrowUp size={16}/></button>
                    <button className="icon-button" disabled={index === assigned.length - 1} title={t('tags.moveDown.title')}
                            onClick={() => move(index, 1)}><ArrowDown size={16}/></button>
                    <button onClick={() => assign(assignedGuids.filter(guid => guid !== tag.guid))}>{t('tags.unassign.label')}</button>
                    {deletingGuid === tag.guid
                        ? <button className="tag-delete-confirm" onClick={() => dotNetApi.appApiDeleteTag(tag.guid)}
                                  onBlur={() => setDeletingGuid(undefined)} autoFocus>{t('tags.delete.confirm')}</button>
                        : <button className="icon-button" title={t('tags.delete.title')}
                                  onClick={() => setDeletingGuid(tag.guid)}><Trash2 size={16}/></button>}
                </div>
            ))}

            <div className="tag-row">
                {others.length > 0 && <select value="" onChange={e => assign([...assignedGuids, e.target.value])}>
                    <option value="" disabled>{t('tags.add.label')}</option>
                    {others.map(tag => <option key={tag.guid} value={tag.guid}>{censored ? '████' : tag.name}</option>)}
                </select>}
                <input type={censored ? 'password' : 'text'} value={newName} placeholder={t('tags.new.placeholder')} className="tag-name"
                       onChange={e => setNewName(e.target.value)}
                       onKeyDown={e => e.key === 'Enter' && create()}/>
                <button onClick={create} disabled={!newName.trim()}>{t('tags.create.label')}</button>
            </div>

            {problem && <p className="tag-problem">{problem}</p>}
        </div>
    );
}

export default TagEditor;
