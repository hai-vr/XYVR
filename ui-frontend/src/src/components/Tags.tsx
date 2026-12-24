import {createContext, type ReactNode, useContext, useEffect, useMemo, useState} from "react";
import {DotNetApi} from "../DotNetApi.ts";
import type {FrontIndividual, FrontTag} from "../types/CoreTypes.ts";

interface TagsValue {
    tags: FrontTag[];
    /** The color of the first of the tags of that individual which has one. */
    nameColorOf: (individual?: FrontIndividual) => string | undefined;
}

const TagsContext = createContext<TagsValue>({tags: [], nameColorOf: () => undefined});

export const useTags = () => useContext(TagsContext);

export function TagsProvider({children}: { children: ReactNode }) {
    const [tags, setTags] = useState<FrontTag[]>([]);

    useEffect(() => {
        let updated = false;
        const tagsUpdated = (event: any) => {
            updated = true;
            setTags(event.detail);
        };
        window.addEventListener('tagsUpdated', tagsUpdated);

        const load = async () => {
            const loaded: FrontTag[] = JSON.parse(await new DotNetApi().appApiGetTags());
            // An update which arrived in the meantime is newer.
            if (!updated) setTags(loaded);
        };
        load();

        return () => window.removeEventListener('tagsUpdated', tagsUpdated);
    }, []);

    const value = useMemo(() => {
        const colors = new Map(tags.map(tag => [tag.guid, tag.color]));
        return {
            tags,
            nameColorOf: (individual?: FrontIndividual) => {
                const guid = individual?.tags?.find(it => colors.get(it));
                return guid ? colors.get(guid)! : undefined;
            }
        };
    }, [tags]);

    return <TagsContext.Provider value={value}>{children}</TagsContext.Provider>;
}
